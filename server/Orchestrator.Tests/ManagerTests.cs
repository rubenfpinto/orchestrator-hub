using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Orchestrator.Contracts;
using Orchestrator.Hub.Data;
using Orchestrator.Hub.Push;
using Orchestrator.Hub.Teams;
using Orchestrator.Runner;
using Orchestrator.Runner.Sessions;

namespace Orchestrator.Tests;

/// <summary>O gestor, com agentes a fingir. As ferramentas passam pelo servidor MCP verdadeiro, num processo à parte.</summary>
public sealed class ManagerTests
{
    private const string Ready = "001-ready.md";

    private sealed class Scene(TestHub hub, PairResponse pair, RunnerOptions options) : IAsyncDisposable
    {
        private TestRunner? _runner;
        public TestHub Hub => hub;
        public RunnerOptions Options => options;
        public string Repo { get; } = Path.Combine(hub.Folder, "repo");
        public string Api => $"/api/teams/{pair.TeamId}";
        public string ProjectApi => $"{Api}/projects/demo";
        public SessionInfo Manager { get; private set; } = null!;

        public static async Task<Scene> Start(Action<RunnerOptions>? change = null)
        {
            var hub = await TestHub.Start();
            await hub.CreateAccount();
            var pair = await hub.PairTeam();
            var options = TestRunner.WriteLocalData(hub);
            change?.Invoke(options);
            var file = Path.Combine(options.DataRoot, "agents.json");
            var json = JsonNode.Parse(File.ReadAllText(file))!;
            var fake = json["agents"]!["fake"]!;
            (fake["models"], fake["efforts"], fake["activityHooks"]) = (new JsonArray("opus", "sonnet"), new JsonArray("low", "high"), true);
            File.WriteAllText(file, json.ToJsonString());
            var scene = new Scene(hub, pair, options);
            scene.Git("init", "-b", "main");
            scene.Git("config", "user.name", "Test");
            scene.Git("config", "user.email", "test@example.com");
            scene.Commit("Start");
            await scene.Connect();
            await scene.Open();
            return scene;
        }

        public async Task Open()
        {
            var response = await hub.Http.PostAsync($"{ProjectApi}/manager", null);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            Manager = (await response.Content.ReadFromJsonAsync<SessionInfo>())!;
        }

        private async Task Connect()
        {
            _runner = await TestRunner.Start(hub, pair, options);
            await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        }

        public async Task Restart()
        {
            await _runner!.DisposeAsync();
            await hub.WaitForTeam(t => !t.Online);
            await Connect();
        }

        public string Git(params string[] arguments)
        {
            var start = new ProcessStartInfo("git", arguments) { WorkingDirectory = Repo, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error.Result);
            return output.Trim();
        }

        public void Commit(string message)
        {
            Git("add", "-A");
            Git("commit", "-m", message);
        }

        public string DirectoryOf(string session) => Path.Combine(options.SessionsDir, session);

        /// <summary>O que o Claude Code diria pelos hooks.</summary>
        public void Say(string session, AgentActivity activity) => ActivityHook.Save(DirectoryOf(session), new ActivityState(activity, null));

        /// <summary>O agente trabalhou, fez commit e parou.</summary>
        public async Task Finish(string session, string? file = null)
        {
            Say(session, AgentActivity.Working);
            await hub.WaitForTeam(t => t.Sessions.Any(s => s.Id == session && s.Activity == AgentActivity.Working));
            if (file is not null)
            {
                File.AppendAllText(Path.Combine(Repo, file), "work\n");
                Git("add", file);
                Git("commit", "-m", $"Change {file}");
            }
            Say(session, AgentActivity.Waiting);
        }

        public async Task<(string Text, bool Failed)> Tool(string name, object? arguments = null)
        {
            var start = new ProcessStartInfo(Path.Combine(TestRunner.ProgramDir, "Orchestrator.Runner.exe"), [ManagerServer.Command, DirectoryOf(Manager.Id)])
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardInputEncoding = new System.Text.UTF8Encoding(false) };
            using var process = Process.Start(start)!;
            async Task Send(object message) => await process.StandardInput.WriteAsync(JsonSerializer.Serialize(message) + "\n");
            async Task<JsonNode> Receive() => JsonNode.Parse((await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(40)))!)!;
            await Send(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-06-18" } });
            await Send(new { jsonrpc = "2.0", method = "notifications/initialized" });
            Assert.Equal("orchestrator", (string?)(await Receive())["result"]!["serverInfo"]!["name"]);
            await Send(new { jsonrpc = "2.0", id = 2, method = "tools/list" });
            Assert.Contains((await Receive())["result"]!["tools"]!.AsArray(), t => (string?)t!["name"] == name);
            await Send(new { jsonrpc = "2.0", id = 3, method = "tools/call", @params = new { name, arguments = arguments ?? new { } } });
            var result = (await Receive())["result"]!;
            process.StandardInput.Close();
            await process.WaitForExitAsync();
            return ((string)result["content"]![0]!["text"]!, (bool)result["isError"]!);
        }

        public async Task<string> Accepted(string name, object? arguments = null)
        {
            var (text, failed) = await Tool(name, arguments);
            Assert.False(failed, text);
            return text;
        }

        public async Task<string> Refused(string name, object? arguments = null)
        {
            var (text, failed) = await Tool(name, arguments);
            Assert.True(failed, text);
            return text;
        }

        public Task<HttpResponseMessage> Decide(string action, string plan) => hub.Http.PostAsJsonAsync($"{ProjectApi}/plan/{action}", new { plan });

        public async Task<ManagerPlan> WaitForPlan(Func<ManagerPlan, bool> ready)
        {
            try
            {
                return (await hub.WaitForTeam(t => t.Projects[0].Plan is { } plan && ready(plan))).Projects[0].Plan!;
            }
            catch (OperationCanceledException)
            {
                var team = await hub.WaitForTeam(_ => true);
                throw new TimeoutException(JsonSerializer.Serialize(new { team.Projects[0].Plan, team.Projects[0].Board, Sessions = team.Sessions.Select(s => new { s.Id, Kind = $"{s.Kind}", Status = $"{s.Status}", Activity = $"{s.Activity}", s.UsesSlot, s.Error }) }));
            }
        }

        public async Task Approve()
        {
            var plan = await WaitForPlan(p => p.Status == PlanStatus.Proposed);
            var response = await Decide("approve", plan.Id);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            await WaitForPlan(p => p.Status == PlanStatus.Approved);
        }

        public async Task<string> StepAgent(int number, PlanStepState state) =>
            (await WaitForPlan(p => p.Steps[number - 1] is { SessionId: not null } step && step.State == state)).Steps[number - 1].SessionId!;

        public ProjectPlans Stored => new ManagerPlans(options).Get("demo");

        public string Terminal
        {
            get
            {
                using var stream = new FileStream(Path.Combine(DirectoryOf(Manager.Id), LiveTerminal.LogFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return TerminalReader.Plain(new StreamReader(stream).ReadToEnd()).Replace("\r", "").Replace("\n", "");
            }
        }

        public async Task WaitForNotice(string text)
        {
            for (var end = DateTime.UtcNow.AddSeconds(20); DateTime.UtcNow < end; await Task.Delay(100)) if (Terminal.Contains(text)) return;
            Assert.Fail($"\"{text}\" not in {Terminal}");
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var session in (await hub.WaitForTeam(_ => true)).Sessions.Where(s => s.Status is SessionStatus.Running or SessionStatus.Queued))
                await hub.Http.PostAsync($"{Api}/sessions/{session.Id}/stop", null);
            await hub.WaitForTeam(t => t.Sessions.All(s => s.Status is not (SessionStatus.Running or SessionStatus.Queued)));
            await _runner!.DisposeAsync();
            foreach (var file in Directory.EnumerateFiles(hub.Folder, "*", SearchOption.AllDirectories).Where(f => f.Contains(".git"))) File.SetAttributes(file, FileAttributes.Normal);
            await hub.DisposeAsync();
        }
    }

    private static object Task_(string file, bool parallel = false) => new { kind = "task", task = file, parallel };
    private static object New(string title, bool parallel = false) => new { kind = "task", new_task = new { title, type = "feature", text = $"## Objectivo\n{title}" }, parallel };
    private static object ReviewOf(int step) => new { kind = "review", of_step = step };
    private static object Plan(params object[] steps) => new { summary = "The plan", steps };

    [Fact]
    public async Task The_manager_has_one_session_with_only_its_own_tools()
    {
        await using var scene = await Scene.Start(o => File.WriteAllText(Path.Combine(o.DataRoot, "projects", "demo", "mcp.json"), """{ "mcpServers": { "other": { "command": "x" } } }"""));
        var manager = scene.Manager;
        Assert.Equal((SessionKind.Manager, "manager", "sonnet", false), (manager.Kind, manager.Role, manager.Model, manager.UsesSlot));
        var folder = scene.DirectoryOf(manager.Id);
        var permissions = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "agent-settings.json")))!["permissions"]!;
        var denied = permissions["deny"]!.AsArray().Select(x => (string)x!).ToList();
        foreach (var tool in new[] { "Edit", "Write", "NotebookEdit", "Bash", "PowerShell", "Agent", "Task" }) Assert.Contains(tool, denied);
        Assert.Equal("mcp__orchestrator", (string?)permissions["allow"]!.AsArray().Single());
        Assert.Equal(["orchestrator", "other"], JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "mcp.json")))!["mcpServers"]!.AsObject().Select(s => s.Key).Order());
        Assert.Contains("--tools Read,Grep,Glob,AskUserQuestion,ToolSearch", JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "host.json")))!["CommandLine"]!.ToString());
        Assert.Contains("# Manager of the project", File.ReadAllText(Path.Combine(folder, "instructions.md")));

        // Uma só por projecto, e só por aqui.
        await scene.Open();
        Assert.Equal(manager.Id, scene.Manager.Id);
        var start = new StartSessionRequest("demo", SessionKind.Manager, "fake", "default");
        Assert.Equal(HttpStatusCode.BadRequest, (await scene.Hub.Http.PostAsJsonAsync($"{scene.Api}/sessions", start)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await scene.Hub.Http.PostAsJsonAsync($"{scene.Api}/sessions", start with { Kind = SessionKind.Free, Role = "manager" })).StatusCode);

        // Não ocupa a pasta: uma task arranca na mesma.
        var response = await scene.Hub.Http.PostAsJsonAsync($"{scene.Api}/sessions", new StartSessionRequest("demo", SessionKind.Task, "fake", "default", Ready));
        Assert.Equal(SessionStatus.Running, (await response.Content.ReadFromJsonAsync<SessionInfo>())!.Status);
        var work = JsonNode.Parse(await scene.Accepted("list_work"))!;
        Assert.Equal(Ready, (string?)work["agents"]!.AsArray().Single()!["task"]);
        Assert.DoesNotContain(work["roles"]!.AsArray(), r => (string?)r!["id"] == "manager");
    }

    [Fact]
    public async Task Nothing_starts_outside_the_approved_plan()
    {
        await using var scene = await Scene.Start();
        Assert.Contains("no plan approved", await scene.Refused("start_step", new { step = 1 }));
        foreach (var (steps, reason) in new (object[], string)[]
        {
            ([], "between 1 and"), ([Task_("nothing.md")], "there is no task"), ([Task_("..\\..\\x.md")], "there is no task"), ([Task_("002-idea.md")], "not ready"),
            ([ReviewOf(1)], "earlier step"), ([Task_(Ready), Task_(Ready)], "already in another step"), ([Task_(Ready, true)], "parallel"),
            ([new { kind = "task", task = Ready, role = "manager" }], "no role"), ([new { kind = "task", task = Ready, role = "reviewer" }], "cannot change files"),
            ([new { kind = "task", task = Ready, model = "--dangerously" }], "not available"), ([new { kind = "task", task = Ready, new_task = new { title = "x", type = "bug", text = "y" } }], "exactly one"),
            ([new { kind = "free", task = Ready }], "kind"), ([.. Enumerable.Repeat(New("a"), 11)], "between 1 and"),
        }) Assert.Contains(reason, await scene.Refused("propose_plan", Plan(steps)));
        Assert.Null(scene.Stored.Plan);

        await scene.Accepted("propose_plan", Plan(Task_(Ready), ReviewOf(1), New("Descontos: cupões")));
        var plan = await scene.WaitForPlan(p => p.Status == PlanStatus.Proposed);
        Assert.Equal([("developer", "opus"), ("reviewer", "sonnet"), ("developer", "opus")], plan.Steps.Select(s => (s.Role!, s.Model!)));
        await scene.Hub.WaitForTeam(t => t.Sessions.Any(s => s is { Kind: SessionKind.Manager, Asks: ManagerRequest.Plan }));
        Assert.Contains("no plan approved", await scene.Refused("start_step", new { step = 1 }));
        var detail = (await scene.Hub.Http.GetFromJsonAsync<PlanDetail>($"{scene.ProjectApi}/plan"))!;
        Assert.Contains("Descontos: cupões", detail.NewTasks[3]);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(scene.Repo, "docs", "tasks")).Length);

        // A aprovação vale só para o que se viu.
        await scene.Accepted("propose_plan", Plan(Task_(Ready)));
        await scene.WaitForPlan(p => p.Id != plan.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await scene.Decide("approve", plan.Id)).StatusCode);
        Assert.Contains("no plan approved", await scene.Refused("start_step", new { step = 1 }));
        await scene.Approve();
        Assert.Contains("no step 2", await scene.Refused("start_step", new { step = 2 }));

        var current = await scene.WaitForPlan(p => p.Status == PlanStatus.Approved);
        await scene.Accepted("start_step", new { step = 1 });
        Assert.Contains("already", await scene.Refused("start_step", new { step = 1 }));
        Assert.Equal(HttpStatusCode.OK, (await scene.Decide("stop", current.Id)).StatusCode);
        Assert.Contains("no plan approved", await scene.Refused("message_agent", new { step = 1, message = "x" }));
        // Quem já estava a trabalhar continua.
        var team = await scene.Hub.WaitForTeam(t => t.Projects[0].Plan!.Status == PlanStatus.Stopped);
        Assert.Single(team.Sessions, s => s is { Kind: SessionKind.Task, Status: SessionStatus.Running });

        using var scope = scene.Hub.Services.CreateScope();
        var audit = JsonSerializer.Serialize(await scope.ServiceProvider.GetRequiredService<HubDb>().AuditEntries.AsNoTracking().ToListAsync());
        Assert.Contains("plan_approve", audit);
        Assert.DoesNotContain("Descontos", audit);
    }

    [Fact]
    public async Task A_plan_goes_through_work_review_and_correction_and_stops_at_the_integration()
    {
        await using var scene = await Scene.Start(o => o.PlanRounds = 1);
        var tasks = Path.Combine(scene.Repo, "docs", "tasks");
        scene.Say(scene.Manager.Id, AgentActivity.Working);
        await scene.Accepted("propose_plan", Plan(New("Página de início"), ReviewOf(1), Task_(Ready)));
        await scene.Approve();
        // Com o gestor ocupado, o aviso espera.
        await Task.Delay(500);
        Assert.Single(scene.Stored.Notices);
        Assert.DoesNotContain("[Orchestrator]", scene.Terminal);
        scene.Say(scene.Manager.Id, AgentActivity.Waiting);
        await scene.WaitForNotice("The user approved the plan");

        Assert.Contains("Step 1 is not finished", await scene.Refused("start_step", new { step = 2 }));
        await scene.Accepted("start_step", new { step = 1 });
        const string created = "003-pagina-de-inicio.md";
        Assert.Contains("title: \"Página de início\"\nstatus: pronta", File.ReadAllText(Path.Combine(tasks, created)));
        Assert.Equal("orch/003-pagina-de-inicio", scene.Git("branch", "--show-current"));
        var developer = await scene.StepAgent(1, PlanStepState.Running);
        await scene.Hub.WaitForTeam(t => t.Sessions.Any(s => s is { Kind: SessionKind.Manager, WaitsForAgents: true }));
        Assert.Contains("still working", await scene.Refused("message_agent", new { step = 1, message = "Hurry" }));

        // Pára sem commit: não está acabado.
        await scene.Finish(developer);
        await scene.StepAgent(1, PlanStepState.Waiting);
        await scene.Accepted("message_agent", new { step = 1, message = "Finish it\nand commit" });
        await scene.StepAgent(1, PlanStepState.Running);
        await scene.Finish(developer, "work.txt");
        await scene.StepAgent(1, PlanStepState.Done);
        await scene.WaitForNotice("is in review");
        Assert.Contains("Change work.txt", await scene.Accepted("agent_summary", new { agent = developer }));
        Assert.Contains("no agent", await scene.Refused("agent_summary", new { agent = scene.Manager.Id }));

        Assert.Contains("step 2, is in the plan", await scene.Refused("request_integration", new { step = 1 }));
        await scene.Accepted("start_step", new { step = 2 });
        var reviewer = await scene.StepAgent(2, PlanStepState.Running);
        Assert.Contains("still working", await scene.Refused("request_integration", new { step = 1 }));
        await scene.Finish(reviewer);
        await scene.StepAgent(2, PlanStepState.Done);

        // Uma ronda de correcção, e não mais. A task volta à revisão sozinha.
        await scene.Accepted("message_agent", new { step = 1, message = "Correct line 1" });
        await scene.Hub.WaitForTeam(t => t.Projects[0].Board!.Single().Column == BoardColumn.Doing);
        await scene.Finish(developer, "work.txt");
        await scene.StepAgent(1, PlanStepState.Done);
        Assert.Contains("Ask the user", (await scene.Refused("message_agent", new { step = 1, message = "Again" })).Replace("ask what", "Ask the user"));

        // O plano sobrevive ao reinício do runner.
        await scene.Restart();
        await scene.Accepted("request_integration", new { step = 1 });
        await scene.Hub.WaitForTeam(t => t.Sessions.Any(s => s is { Kind: SessionKind.Manager, Asks: ManagerRequest.Integration }));
        Assert.DoesNotContain("work.txt", scene.Git("ls-tree", "-r", "--name-only", "main"));

        // A seguinte espera na fila até o utilizador concluir esta.
        Assert.Contains("queue", await scene.Accepted("start_step", new { step = 3 }));
        var done = await scene.Hub.Http.PutAsJsonAsync($"{scene.ProjectApi}/board/{created}", new { column = "Done" });
        Assert.True(done.IsSuccessStatusCode, await done.Content.ReadAsStringAsync());
        Assert.Contains("work.txt", scene.Git("ls-tree", "-r", "--name-only", "main"));
        Assert.False(File.Exists(Path.Combine(tasks, created)));
        Assert.Empty(scene.Stored.Created);
        await scene.WaitForPlan(p => p.Integrate is null && p.Steps[0].State == PlanStepState.Completed && p.Steps[2].State == PlanStepState.Running);
        var last = await scene.StepAgent(3, PlanStepState.Running);
        await scene.Finish(last, "other.txt");
        await scene.StepAgent(3, PlanStepState.Done);
        Assert.True((await scene.Hub.Http.PutAsJsonAsync($"{scene.ProjectApi}/board/{Ready}", new { column = "Done" })).IsSuccessStatusCode);
        await scene.WaitForPlan(p => p.Status == PlanStatus.Complete);
        await scene.WaitForNotice("The plan is complete");
    }

    [Fact]
    public async Task New_tasks_in_parallel_share_the_branch_and_do_not_block_each_other()
    {
        await using var scene = await Scene.Start();
        await scene.Accepted("propose_plan", Plan(New("First"), New("Second", true), ReviewOf(2)));
        await scene.Approve();
        await scene.Accepted("start_step", new { step = 1 });
        await scene.Accepted("start_step", new { step = 2 });
        var (first, second) = (await scene.StepAgent(1, PlanStepState.Running), await scene.StepAgent(2, PlanStepState.Running));
        // O ficheiro da outra task continua por commitar.
        await scene.Finish(first, "a.txt");
        await scene.StepAgent(1, PlanStepState.Done);
        Assert.Contains("not finished", await scene.Refused("start_step", new { step = 3 }));
        await scene.Finish(second, "b.txt");
        await scene.StepAgent(2, PlanStepState.Done);

        // O utilizador pára um agente: o gestor é avisado, mas não o volta a lançar sozinho.
        await scene.Accepted("start_step", new { step = 3 });
        var reviewer = await scene.StepAgent(3, PlanStepState.Running);
        await scene.Hub.Http.PostAsync($"{scene.Api}/sessions/{reviewer}/stop", null);
        await scene.StepAgent(3, PlanStepState.Failed);
        Assert.Contains("ask before starting", string.Join("", scene.Stored.Notices));
        await scene.Accepted("start_step", new { step = 3 });
        Assert.NotEqual(reviewer, await scene.StepAgent(3, PlanStepState.Running));
        await scene.Accepted("stop_agent", new { step = 3 });
        await scene.StepAgent(3, PlanStepState.Failed);

        // O utilizador pode concluir sem esperar pela revisão, e o plano acaba na mesma.
        foreach (var file in new[] { "003-first.md", "004-second.md" })
        {
            var done = await scene.Hub.Http.PutAsJsonAsync($"{scene.ProjectApi}/board/{file}", new { column = "Done" });
            Assert.True(done.IsSuccessStatusCode, await done.Content.ReadAsStringAsync());
        }
        await scene.WaitForPlan(p => p.Status == PlanStatus.Complete);
    }

    [Fact]
    public void The_user_is_notified_only_when_the_manager_needs_something()
    {
        var team = new Team { Name = "PC", MachineName = "PC", TokenHash = "" };
        var working = new SessionInfo { Id = "1", ProjectId = "p", ProjectName = "P", Title = "P", Kind = SessionKind.Manager, Agent = "a", Profile = "d", Status = SessionStatus.Running, Activity = AgentActivity.Working };
        var stopped = working with { Activity = AgentActivity.Waiting };
        NotificationKind? Kind(SessionInfo before, SessionInfo after) => Notifications.For(team, before, after)?.Kind;
        Assert.Equal(NotificationKind.Finished, Kind(working, stopped));
        Assert.Null(Kind(working, stopped with { WaitsForAgents = true }));
        Assert.Equal(NotificationKind.PlanReady, Kind(working, working with { Asks = ManagerRequest.Plan }));
        Assert.Null(Kind(working with { Asks = ManagerRequest.Plan }, stopped with { Asks = ManagerRequest.Plan }));
        Assert.Equal(NotificationKind.IntegrationReady, Kind(stopped, stopped with { Asks = ManagerRequest.Integration }));
    }
}
