using System.Diagnostics;
using Orchestrator.Runner.Hosting;
using System.Text.Json.Nodes;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging.Abstractions;
using Orchestrator.Contracts;
using Orchestrator.Hub.Teams;
using Orchestrator.Runner;
using Orchestrator.Runner.Sessions;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Tests;

/// <summary>Browser → Hub → runner → terminal verdadeiro, com um agente a fingir (cmd.exe). Não usa nenhuma IA.</summary>
public sealed class EndToEndTests
{
    [Fact]
    public async Task Session_runs_remotely_from_start_to_resume()
    {
        Environment.SetEnvironmentVariable("ORCH_TEST_SECRET", "leaked");
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        await using var runner = await TestRunner.Start(hub, pair);

        var team = await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1 && t.Agents.Count == 1);
        Assert.Equal(2, team.Projects[0].TaskCount);

        var detail = await hub.Http.GetFromJsonAsync<ProjectDetail>($"/api/teams/{team.Id}/projects/demo");
        Assert.Equal("# Demo", detail!.Context);
        Assert.Equal(["pronta", "por-detalhar"], detail.Tasks.Select(t => t.Status));

        Task<HttpResponseMessage> Start(StartSessionRequest r) => hub.Http.PostAsJsonAsync($"/api/teams/{team.Id}/sessions", r);
        Assert.Equal(HttpStatusCode.BadRequest, (await Start(new("demo", SessionKind.Task, "fake", "default", "002-idea.md"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Start(new("demo", SessionKind.Task, "fake", "default", "../../CONTEXT.md"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Start(new("../demo", SessionKind.Free, "fake", "default"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Start(new("demo", SessionKind.Free, "fake", "default", Model: "--dangerously-skip-permissions"))).StatusCode);

        var started = await Start(new("demo", SessionKind.Task, "fake", "default", "001-ready.md"));
        started.EnsureSuccessStatusCode();
        var session = (await started.Content.ReadFromJsonAsync<SessionInfo>())!;
        Assert.Equal("Demo · 001 Ready task", session.Title);

        await using var browser = hub.BrowserConnection();
        var terminal = new TerminalReader();
        browser.On<Guid, string, long, string>(nameof(IAppClient.TerminalOutput), (_, _, seq, data) => terminal.Output(seq, data));
        await browser.StartAsync();
        var opened = await browser.InvokeAsync<CommandResult<TerminalSnapshot>>(nameof(AppHub.OpenTerminal), team.Id, session.Id);
        Assert.True(opened.Value!.Live);
        terminal.Begin(opened.Value);

        // A variável retirada não chega ao agente; a pasta do perfil chega.
        await terminal.WaitFor("ready-%ORCH_TEST_SECRET%-");
        await terminal.WaitFor("profile-a");
        await browser.InvokeAsync(nameof(AppHub.SendInput), team.Id, session.Id, "set /a 40+2 & echo ol\u00e1\r");
        await terminal.WaitFor("42ol\u00e1");

        // Estado vindo do hook.
        ActivityHook.Handle(Path.Combine(runner.Options.SessionsDir, session.Id), """{"hook_event_name":"Notification","message":"Permission needed"}""");
        var waiting = await hub.WaitForTeam(t => t.Sessions.Any(s => s.Activity == AgentActivity.NeedsAttention));
        Assert.Equal("Permission needed", waiting.Sessions[0].ActivityMessage);

        await browser.InvokeAsync(nameof(AppHub.SendInput), team.Id, session.Id, "exit 3\r");
        var ended = await hub.WaitForTeam(t => t.Sessions.Any(s => s.Id == session.Id && s.Status == SessionStatus.Ended));
        Assert.Equal(3, ended.Sessions[0].ExitCode);

        var log = await browser.InvokeAsync<CommandResult<TerminalSnapshot>>(nameof(AppHub.OpenTerminal), team.Id, session.Id);
        Assert.False(log.Value!.Live);
        Assert.Contains("42ol\u00e1", TerminalReader.Plain(log.Value.Data));

        var resumed = await hub.Http.PostAsync($"/api/teams/{team.Id}/sessions/{session.Id}/resume", null);
        resumed.EnsureSuccessStatusCode();
        var second = (await resumed.Content.ReadFromJsonAsync<SessionInfo>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await hub.Http.PostAsync($"/api/teams/{team.Id}/sessions/{session.Id}/resume", null)).StatusCode);
        (await hub.Http.PostAsync($"/api/teams/{team.Id}/sessions/{second.Id}/stop", null)).EnsureSuccessStatusCode();
        await hub.WaitForTeam(t => t.Sessions.Any(s => s.Id == second.Id && s.Status == SessionStatus.Ended));
    }

    [Fact]
    public async Task Conversation_is_read_and_requests_are_answered_from_the_hub()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        var options = TestRunner.WriteLocalData(hub);
        options.InterruptMilliseconds = 100;
        await using var runner = await TestRunner.Start(hub, pair, options);
        await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        var started = await hub.Http.PostAsJsonAsync($"/api/teams/{pair.TeamId}/sessions", new StartSessionRequest("demo", SessionKind.Free, "fake", "default"));
        var session = (await started.Content.ReadFromJsonAsync<SessionInfo>())!;
        Assert.True(session.HasChat);
        var api = $"/api/teams/{pair.TeamId}/sessions/{session.Id}";
        var directory = Path.Combine(options.SessionsDir, session.Id);
        var stored = JsonSerializer.Deserialize<StoredSession>(File.ReadAllText(Path.Combine(directory, "session.json")))!;
        var file = ClaudeUsage.ConversationFile(Path.Combine(options.DataRoot, "profile-a"), stored.WorkingDirectory, stored.AgentSessionId!);

        // Ainda sem conversa, e depois só o que é novo.
        var page = (await hub.Http.GetFromJsonAsync<ChatPage>($"{api}/chat"))!;
        Assert.Empty(page.Items);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """{"type":"user","message":{"content":"Hello"}}""" + "\n");
        page = (await hub.Http.GetFromJsonAsync<ChatPage>($"{api}/chat?after={page.End}"))!;
        Assert.Equal("Hello", Assert.Single(page.Items).Text);
        Assert.Empty((await hub.Http.GetFromJsonAsync<ChatPage>($"{api}/chat?after={page.End}"))!.Items);
        Assert.True((await hub.Http.GetFromJsonAsync<ChatPage>($"{api}/chat?after=9999"))!.Restarted);

        // O hook verdadeiro, como o Claude Code o corre: fica à espera e escreve a resposta.
        Process Hook(string command)
        {
            var process = Process.Start(new ProcessStartInfo(Path.Combine(TestRunner.ProgramDir, "Orchestrator.Runner.exe"), [AgentRequests.Command, directory])
                { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            process.StandardInput.Write(JsonSerializer.Serialize(new { hook_event_name = "PermissionRequest", tool_name = "Bash", tool_input = new { command } }));
            process.StandardInput.Close();
            return process;
        }
        async Task<string> RequestId(string command) => (await hub.WaitForTeam(t => t.Sessions[0] is { Activity: AgentActivity.NeedsAttention, RequestId: not null } s && s.ActivityMessage == $"Bash: {command}")).Sessions[0].RequestId!;
        Task<HttpResponseMessage> Answer(string id, RequestAnswer answer) => hub.Http.PostAsJsonAsync($"{api}/requests/{id}", answer);

        using (var hook = Hook("npm test"))
        {
            var id = await RequestId("npm test");
            Assert.Equal("npm test", (await hub.Http.GetFromJsonAsync<AgentRequest>($"{api}/requests/{id}"))!.Parts[0].Text);
            Assert.Equal(HttpStatusCode.BadRequest, (await Answer(id, new(RequestChoice.AllowSession))).StatusCode);
            (await Answer(id, new(RequestChoice.AllowOnce))).EnsureSuccessStatusCode();
            Assert.Contains("""{"behavior":"allow"}""", await hook.StandardOutput.ReadToEndAsync());
            await hub.WaitForTeam(t => t.Sessions[0] is { RequestId: null, Activity: AgentActivity.Working });
            // Uma resposta repetida não chega a lado nenhum.
            Assert.Contains(ErrorCodes.RequestClosed, await (await Answer(id, new(RequestChoice.AllowOnce))).Content.ReadAsStringAsync());
        }
        using (var hook = Hook("git push"))
        {
            // Recusar com uma mensagem: a mensagem segue para o agente.
            (await Answer(await RequestId("git push"), new(RequestChoice.Refuse, Message: "echo instead-%OS%"))).EnsureSuccessStatusCode();
            Assert.Contains("\"interrupt\":true", await hook.StandardOutput.ReadToEndAsync());
            for (var i = 0; !TerminalReader.Plain(ReadShared(Path.Combine(directory, "output.log"))).Contains("instead-Windows_NT"); i++)
            {
                Assert.True(i < 100, "The message did not reach the agent");
                await Task.Delay(100);
            }
        }
        using (var hook = Hook("npm run build"))
        {
            // Respondido no terminal: outro comando não o fecha, o mesmo sim, e o hook acaba sem responder.
            var id = await RequestId("npm run build");
            void Done(string command) => ActivityHook.Handle(directory, JsonSerializer.Serialize(new { hook_event_name = "PostToolUse", tool_name = "Bash", tool_input = new { command } }));
            Done("other");
            await Task.Delay(400);
            Assert.False(hook.HasExited);
            Done("npm run build");
            Assert.Equal("", await hook.StandardOutput.ReadToEndAsync());
            await hub.WaitForTeam(t => t.Sessions[0] is { RequestId: null, Activity: AgentActivity.Working });
            Assert.Equal(HttpStatusCode.Conflict, (await Answer(id, new(RequestChoice.AllowOnce))).StatusCode);
        }
        using (var hook = Hook("npm start"))
        {
            // A sessão acaba com um pedido aberto.
            await RequestId("npm start");
            (await hub.Http.PostAsync($"{api}/stop", null)).EnsureSuccessStatusCode();
            await hub.WaitForTeam(t => t.Sessions[0] is { Status: SessionStatus.Ended, RequestId: null });
            Assert.Equal("", await hook.StandardOutput.ReadToEndAsync());
        }
        // Continua a poder ser lida.
        Assert.Single((await hub.Http.GetFromJsonAsync<ChatPage>($"{api}/chat"))!.Items);
    }

    private static string ReadShared(string file)
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task Tokens_are_counted_per_conversation_and_per_day()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        await using var runner = await TestRunner.Start(hub, pair);
        await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        async Task<SessionInfo> Post(string path, object? body = null)
        {
            var response = await hub.Http.PostAsJsonAsync($"/api/teams/{pair.TeamId}/sessions{path}", body);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<SessionInfo>())!;
        }

        var first = await Post("", new StartSessionRequest("demo", SessionKind.Free, "fake", "default"));
        var stored = JsonSerializer.Deserialize<StoredSession>(File.ReadAllText(Path.Combine(runner.Options.SessionsDir, first.Id, "session.json")))!;
        var file = ClaudeUsage.ConversationFile(Path.Combine(runner.Options.DataRoot, "profile-a"), stored.WorkingDirectory, stored.AgentSessionId!);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, UnitTests.ClaudeResponse("old", 1000, 0, 0, 1, DateTimeOffset.Now.AddDays(-2)) + "\n" + UnitTests.ClaudeResponse("new", 10, 20, 30, 5, DateTimeOffset.Now) + "\n");
        await hub.WaitForTeam(t => t.Sessions.Any(s => s.Usage is { Input: 1010, Output: 6, Context: 65 }));

        // Retomada: outra sessão da mesma conversa, que não conta a dobrar.
        await Post($"/{first.Id}/stop");
        await hub.WaitForTeam(t => t.Sessions[0].Status == SessionStatus.Ended);
        var second = await Post($"/{first.Id}/resume");
        File.AppendAllText(file, UnitTests.ClaudeResponse("newer", 1, 0, 0, 1, DateTimeOffset.Now) + "\n");
        var team = await hub.WaitForTeam(t => t.Usage?.Profiles is [{ Tokens.Responses: 2 }]);
        Assert.Equal(new ProfileUsage("fake", "default", 1, new TokenUsage(11, 20, 30, 6, 2)), team.Usage!.Profiles[0]);
        Assert.Equal(DateOnly.FromDateTime(DateTime.Today), team.Usage.Day);
        await Post($"/{second.Id}/stop");
    }

    [Fact]
    public async Task Profiles_are_created_logged_in_and_show_their_account()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        var options = TestRunner.WriteLocalData(hub);
        // Antes de arrancar: o runner lê logo as contas e guarda o que encontrou.
        SetAccount("profile-a", """{ "loggedIn": true, "email": "a@example.com", "orgName": "Org", "subscriptionType": "max", "accessToken": "secret" }""");
        await using var runner = await TestRunner.Start(hub, pair, options);
        await hub.WaitForTeam(t => t.Online && t.Agents.Count == 1);
        var api = $"/api/teams/{pair.TeamId}";
        var agentsFile = Path.Combine(runner.Options.DataRoot, "agents.json");

        async Task<IReadOnlyList<AccountInfo>> Accounts() => (await hub.Http.GetFromJsonAsync<List<AccountInfo>>($"{api}/accounts"))!;
        void SetAccount(string folder, string json)
        {
            Directory.CreateDirectory(Path.Combine(options.DataRoot, folder));
            File.WriteAllText(Path.Combine(options.DataRoot, folder, "account.json"), json);
        }
        Assert.Equal([new AccountInfo("fake", "default", true, "a@example.com", "Org", "max")], await Accounts());
        Assert.DoesNotContain("secret", await hub.Http.GetStringAsync($"{api}/accounts"));

        var created = await hub.Http.PostAsJsonAsync($"{api}/agents/fake/profiles", new { label = "  Conta Pessoal " });
        created.EnsureSuccessStatusCode();
        Assert.Equal(new ProfileInfo("conta-pessoal", "Conta Pessoal"), await created.Content.ReadFromJsonAsync<ProfileInfo>());
        (await hub.Http.PutAsJsonAsync($"{api}/agents/fake/profiles/conta-pessoal", new { label = "Pessoal" })).EnsureSuccessStatusCode();
        (await hub.Http.PutAsJsonAsync($"{api}/agents/fake/default-profile", new { profile = "conta-pessoal" })).EnsureSuccessStatusCode();
        var team = await hub.WaitForTeam(t => t.Agents[0].DefaultProfile == "conta-pessoal");
        Assert.Equal([new ProfileInfo("conta-pessoal", "Pessoal"), new ProfileInfo("default", "Default")], team.Agents[0].Profiles.Select(p => p with { Account = null }));
        Assert.Contains("kept as it is: ação", File.ReadAllText(agentsFile));

        var before = File.ReadAllText(agentsFile);
        Assert.Equal(HttpStatusCode.BadRequest, (await hub.Http.PostAsJsonAsync($"{api}/agents/fake/profiles", new { label = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await hub.Http.PostAsJsonAsync($"{api}/agents/other/profiles", new { label = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await hub.Http.PutAsJsonAsync($"{api}/agents/fake/default-profile", new { profile = "other" })).StatusCode);
        Assert.Equal(before, File.ReadAllText(agentsFile));

        // Sem resposta do agente não se sabe; depois do login, a conta é lida de novo sem ninguém a pedir.
        Assert.Null((await Accounts()).Single(a => a.Profile == "conta-pessoal").LoggedIn);
        var login = await hub.Http.PostAsync($"{api}/agents/fake/profiles/conta-pessoal/login", null);
        login.EnsureSuccessStatusCode();
        var session = (await login.Content.ReadFromJsonAsync<SessionInfo>())!;
        Assert.Equal((SessionKind.Login, "Login · Fake / Pessoal", false), (session.Kind, session.Title, session.CanResume));
        await using var browser = hub.BrowserConnection();
        var terminal = new TerminalReader();
        browser.On<Guid, string, long, string>(nameof(IAppClient.TerminalOutput), (_, _, seq, data) => terminal.Output(seq, data));
        await browser.StartAsync();
        terminal.Begin((await browser.InvokeAsync<CommandResult<TerminalSnapshot>>(nameof(AppHub.OpenTerminal), team.Id, session.Id)).Value!);
        await terminal.WaitFor("fake-conta-pessoal");
        SetAccount("perfis/fake-conta-pessoal", """{ "loggedIn": false }""");
        await browser.InvokeAsync(nameof(AppHub.SendInput), team.Id, session.Id, "exit\r");
        await hub.WaitForTeam(t => t.Sessions[0].Status == SessionStatus.Ended);
        Assert.False((await Accounts()).Single(a => a.Profile == "conta-pessoal").LoggedIn);

        Assert.Equal(HttpStatusCode.BadRequest, (await hub.Http.PostAsJsonAsync($"{api}/sessions", new StartSessionRequest("demo", SessionKind.Login, "fake", "default"))).StatusCode);
    }

    [Fact]
    public async Task Projects_are_registered_from_the_projects_folder_and_archived()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        var options = TestRunner.WriteLocalData(hub);
        // Sem devRoot, os projectos estão ao lado da pasta do Orchestrator; "repo" já está registado como "demo".
        var dev = Path.Combine(hub.Folder, "dev");
        var settings = Path.Combine(options.DataRoot, "settings.json");
        foreach (var folder in new[] { "Site novo", "Outro", ".hidden", "_old", "Copy", "Demo" }) Directory.CreateDirectory(Path.Combine(dev, folder));
        File.WriteAllText(Path.Combine(dev, "Copy", ".git"), "gitdir: elsewhere");
        await using var runner = await TestRunner.Start(hub, pair, options);
        await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        var api = $"/api/teams/{pair.TeamId}";
        async Task<List<string>> Folders() => (await hub.Http.GetFromJsonAsync<List<string>>($"{api}/project-folders"))!;
        Task<HttpResponseMessage> Add(string folder) => hub.Http.PostAsJsonAsync($"{api}/projects", new { folder });

        Assert.Contains("dev", await Folders());
        Assert.DoesNotContain("repo", await Folders());
        File.WriteAllText(settings, JsonSerializer.Serialize(new { devRoot = dev }));
        Assert.Equal(["Outro", "Site novo"], await Folders());

        var added = await Add("site novo");
        added.EnsureSuccessStatusCode();
        Assert.Equal(new ProjectInfo("Site novo", "Site novo", false, 0, "fake", "default", Limits.Highest), (await added.Content.ReadFromJsonAsync<ProjectInfo>())! with { ReadyTasks = null, Board = null });
        await hub.WaitForTeam(t => t.Projects.Count == 2);
        Assert.Equal(["Outro"], await Folders());
        var file = Path.Combine(options.DataRoot, "projects", "Site novo", "project.json");
        Assert.Equal(Path.Combine(dev, "Site novo"), JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("repoPath").GetString());

        Assert.Equal(HttpStatusCode.Conflict, (await Add("Site novo")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Add("Demo")).StatusCode);
        foreach (var folder in new[] { "missing", "Copy", "_old", "..", @"..\repo", dev, "" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Add(folder)).StatusCode);

        // Arquivar guarda os campos que o runner não conhece.
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"name\"", "\"notes\": \"ação\", \"name\""));
        var archive = $"{api}/projects/Site%20novo/archived";
        (await hub.Http.PutAsJsonAsync(archive, new { archived = true })).EnsureSuccessStatusCode();
        await hub.WaitForTeam(t => t.Projects.Any(p => p is { Id: "Site novo", Archived: true }));
        Assert.Contains("ação", File.ReadAllText(file));
        (await hub.Http.PutAsJsonAsync(archive, new { archived = false })).EnsureSuccessStatusCode();
        await hub.WaitForTeam(t => t.Projects.All(p => !p.Archived));
        Assert.DoesNotContain("archived", File.ReadAllText(file));
        Assert.Equal(HttpStatusCode.NotFound, (await hub.Http.PutAsJsonAsync($"{api}/projects/missing/archived", new { archived = true })).StatusCode);
    }

    [Fact]
    public async Task Organise_runs_in_the_main_repository_with_its_instructions_and_the_chosen_categories()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        var options = TestRunner.WriteLocalData(hub);
        var global = Path.Combine(options.DataRoot, "global");
        var projectDir = Path.Combine(options.DataRoot, "projects", "demo");
        void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        Write(Path.Combine(global, "stacks", "dotnet.md"), "RULES-DOTNET");
        Write(Path.Combine(global, "topics", "deploy.md"), "RULES-DEPLOY");
        // Os documentos estão em docs/, mas a pasta normal passa a ser "documents"; uma categoria predefinida já não existe.
        Write(Path.Combine(options.DataRoot, "settings.json"), """{ "docsDirs": ["documents", "docs"] }""");
        var project = JsonNode.Parse(File.ReadAllText(Path.Combine(projectDir, "project.json")))!;
        project["defaultCategories"] = new JsonArray("stacks/dotnet", "stacks/gone");
        Write(Path.Combine(projectDir, "project.json"), project.ToJsonString());
        var agents = JsonNode.Parse(File.ReadAllText(Path.Combine(options.DataRoot, "agents.json")))!;
        foreach (var name in new[] { "launch", "resume" }) agents["agents"]!["fake"]!["args"]![name]!.AsArray().Add(new JsonArray("--add-dir", "{extraDir}"));
        Write(Path.Combine(options.DataRoot, "agents.json"), agents.ToJsonString());

        await using var runner = await TestRunner.Start(hub, pair, options);
        await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        var api = $"/api/teams/{pair.TeamId}";
        Task<HttpResponseMessage> Request(SessionKind kind, params string[]? categories) =>
            hub.Http.PostAsJsonAsync($"{api}/sessions", new StartSessionRequest("demo", kind, "fake", "default", Isolated: kind == SessionKind.Organize, Categories: categories));
        async Task<(SessionInfo Session, string Instructions, string Command)> Launched(Task<HttpResponseMessage> request)
        {
            var response = await request;
            response.EnsureSuccessStatusCode();
            var session = (await response.Content.ReadFromJsonAsync<SessionInfo>())!;
            var directory = Path.Combine(options.SessionsDir, session.Id);
            var instructions = Path.Combine(directory, "instructions.md");
            var launch = HostFiles.ReadLaunch(directory);
            (await hub.Http.PostAsync($"{api}/sessions/{session.Id}/stop", null)).EnsureSuccessStatusCode();
            await hub.WaitForTeam(t => t.Sessions.Any(s => s.Id == session.Id && s.Status == SessionStatus.Ended));
            return (session, File.Exists(instructions) ? File.ReadAllText(instructions) : "", launch.CommandLine);
        }

        var detail = (await hub.Http.GetFromJsonAsync<ProjectDetail>($"{api}/projects/demo"))!;
        Assert.Equal(["stacks/dotnet", "topics/deploy"], detail.Categories);
        Assert.Equal(["stacks/dotnet", "stacks/gone"], detail.DefaultCategories);

        // Sem as instruções do modo não se lança: o agente não sabia que tem de propor primeiro.
        Assert.Contains("instructions_missing", await (await Request(SessionKind.Organize, null)).Content.ReadAsStringAsync());
        Write(Path.Combine(global, "modes", "organize.md"), "ORGANISE rules in {projectRules}, general in {globalProposals}, {unknown}");

        var organize = await Launched(Request(SessionKind.Organize, "topics/deploy"));
        Assert.Equal((SessionKind.Organize, null), (organize.Session.Kind, organize.Session.Copy));
        Assert.Contains($"ORGANISE rules in {Path.Combine(projectDir, "rules.md")}, general in {Path.Combine(projectDir, "para-global.md")}, {{unknown}}", organize.Instructions);
        Assert.Contains("are kept in `documents/`", organize.Instructions);
        Assert.Contains("They are currently in `docs/`", organize.Instructions);
        Assert.Contains("RULES-DEPLOY", organize.Instructions);
        Assert.DoesNotContain("RULES-DOTNET", organize.Instructions);
        Assert.Contains($"--add-dir {projectDir}", organize.Command);
        var resumed = await Launched(hub.Http.PostAsync($"{api}/sessions/{organize.Session.Id}/resume", null));
        Assert.Contains($"--add-dir {projectDir}", resumed.Command);

        // Sem escolha ficam as do projecto; as outras sessões não vêem a pasta do Orchestrator nem mudam documentos.
        var free = await Launched(Request(SessionKind.Free, null));
        Assert.Contains("RULES-DOTNET", free.Instructions);
        Assert.DoesNotContain("RULES-DEPLOY", free.Instructions);
        Assert.Contains("are kept in `docs/`", free.Instructions);
        Assert.DoesNotContain("They are currently", free.Instructions);
        Assert.DoesNotContain("--add-dir", free.Command);
        Assert.DoesNotContain("RULES-", (await Launched(Request(SessionKind.Free))).Instructions);
        Assert.Contains("category_not_found", await (await Request(SessionKind.Free, "../core")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Preview_shows_what_would_start_and_the_last_choice_of_a_task_is_kept()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        var options = TestRunner.WriteLocalData(hub);
        var agentsFile = Path.Combine(options.DataRoot, "agents.json");
        var agents = JsonNode.Parse(File.ReadAllText(agentsFile))!;
        foreach (var group in new JsonArray[] { new("--model", "{model}"), new("--settings", "{settings}"), new("--text", "{firstMessage}") })
            agents["agents"]!["fake"]!["args"]!["launch"]!.AsArray().Add(group);
        agents["agents"]!["fake"]!["activityHooks"] = true;
        File.WriteAllText(agentsFile, agents.ToJsonString());
        File.WriteAllText(Path.Combine(options.DataRoot, "projects", "demo", "rules.md"), $"Rules are in {options.DataRoot}");
        File.WriteAllText(Path.Combine(options.DataRoot, "settings.json"), """{ "tasksPerPage": 5 }""");
        await using var runner = await TestRunner.Start(hub, pair, options);
        await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        var api = $"/api/teams/{pair.TeamId}";
        async Task<TaskDetail> ReadyTask() => (await hub.Http.GetFromJsonAsync<TaskDetail>($"{api}/projects/demo/tasks/001-ready.md"))!;
        var request = new StartSessionRequest("demo", SessionKind.Task, "fake", "default", "001-ready.md", "big", "high", Categories: []);

        Assert.Equal(5, (await hub.Http.GetFromJsonAsync<ProjectDetail>($"{api}/projects/demo"))!.TasksPerPage);
        Assert.Null((await ReadyTask()).LastChoice);
        var response = await hub.Http.PostAsJsonAsync($"{api}/sessions/preview", request);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Path.GetFileName(hub.Folder), text);
        var preview = JsonSerializer.Deserialize<LaunchPreview>(text, JsonSerializerOptions.Web)!;
        Assert.Equal(["global/core.md", "global/roles/developer.md", "projects/demo/rules.md"], preview.Parts);
        Assert.Contains("Rules are in <Orchestrator>", preview.Instructions);
        Assert.Contains("""Carry out the task "Ready task" """, preview.FirstMessage);
        Assert.Contains(@"--model big --settings <session>\agent-settings.json --text …", preview.Command);

        // Não criou nada nem conta como escolha; um pedido que não arrancava também não se pré-visualiza.
        Assert.Empty(Directory.GetDirectories(options.SessionsDir));
        Assert.Null((await ReadyTask()).LastChoice);
        Assert.Contains("task_not_ready", await (await hub.Http.PostAsJsonAsync($"{api}/sessions/preview", request with { TaskFile = "002-idea.md" })).Content.ReadAsStringAsync());

        var started = await hub.Http.PostAsJsonAsync($"{api}/sessions", request);
        started.EnsureSuccessStatusCode();
        var session = (await started.Content.ReadFromJsonAsync<SessionInfo>())!;
        var directory = Path.Combine(options.SessionsDir, session.Id);
        string Short(string value) => value.Replace(directory, "<session>").Replace(options.DataRoot, "<Orchestrator>");
        Assert.Equal(preview.Instructions, Short(File.ReadAllText(Path.Combine(directory, "instructions.md"))));
        Assert.Contains(preview.FirstMessage, Short(HostFiles.ReadLaunch(directory).CommandLine).Replace("\\\"", "\""));
        var choice = (await ReadyTask()).LastChoice!;
        Assert.Equal(("fake", "default", "big", "high", 0), (choice.Agent, choice.Profile, choice.Model, choice.Effort, choice.Categories!.Count));
        (await hub.Http.PostAsync($"{api}/sessions/{session.Id}/stop", null)).EnsureSuccessStatusCode();
        await hub.WaitForTeam(t => t.Sessions[0].Status == SessionStatus.Ended);

        // Um ficheiro estragado não impede de ver a task.
        File.WriteAllText(options.ChoicesFile, "{");
        Assert.Null((await ReadyTask()).LastChoice);
    }

    [Fact]
    public async Task Offline_team_is_shown_as_offline_and_rejects_commands()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        var runner = await TestRunner.Start(hub, pair);
        await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        await runner.DisposeAsync();

        var team = await hub.WaitForTeam(t => !t.Online);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await hub.Http.GetAsync($"/api/teams/{team.Id}/projects/demo")).StatusCode);
    }
}
