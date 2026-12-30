using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Orchestrator.Contracts;
using Orchestrator.Hub.Teams;
using Orchestrator.Runner;
using Orchestrator.Runner.Sessions;

namespace Orchestrator.Tests;

/// <summary>Os limites e a fila, com agentes a fingir. O estado de cada agente é escrito como os hooks o escrevem.</summary>
public sealed class QueueTests
{
    private sealed class Scene(TestHub hub, PairResponse pair, RunnerOptions options) : IAsyncDisposable
    {
        public TestHub Hub => hub;
        public PairResponse Pair => pair;
        public RunnerOptions Options => options;
        public TestRunner? Runner;
        public string Api => $"/api/teams/{pair.TeamId}";

        public static async Task<Scene> Start(int pc, int project, int account = 50)
        {
            var hub = await TestHub.Start(agentsPerAccount: account);
            await hub.CreateAccount();
            var pair = await hub.PairTeam();
            var options = TestRunner.WriteLocalData(hub);
            (options.AgentsPerPc, options.AgentsPerProject) = (pc, project);
            var other = Path.Combine(options.DataRoot, "projects", "other");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "project.json"), JsonSerializer.Serialize(new { name = "Other", repoPath = Path.Combine(hub.Folder, "repo") }));
            var scene = new Scene(hub, pair, options);
            await scene.Connect();
            return scene;
        }

        public async Task Connect()
        {
            Runner = await TestRunner.Start(hub, pair, options);
            await hub.WaitForTeam(t => t.Online && t.Projects.Count == 2);
        }

        public async Task<SessionInfo> Launch(string project = "demo")
        {
            var response = await hub.Http.PostAsJsonAsync($"{Api}/sessions", new StartSessionRequest(project, SessionKind.Free, "fake", "default"));
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<SessionInfo>())!;
        }

        public Task<HttpResponseMessage> Post(string id, string action) => hub.Http.PostAsync($"{Api}/sessions/{id}/{action}", null);

        public void Activity(string id, AgentActivity activity) => ActivityHook.Save(Path.Combine(options.SessionsDir, id), new ActivityState(activity, null));

        public async Task<SessionInfo> Wait(string id, Func<SessionInfo, bool> condition) =>
            (await hub.WaitForTeam(t => t.Sessions.Any(s => s.Id == id && condition(s)))).Sessions.First(s => s.Id == id);

        public Task<SessionInfo> Running(string id) => Wait(id, s => s.Status == SessionStatus.Running);

        /// <summary>Várias voltas da fila sem a sessão sair dela.</summary>
        public async Task StaysQueued(string id)
        {
            await Task.Delay(600);
            await Wait(id, s => s.Status == SessionStatus.Queued);
        }

        public async ValueTask DisposeAsync()
        {
            if (Runner is not null) await Runner.DisposeAsync();
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task What_exceeds_the_limits_waits_and_starts_when_there_is_a_place()
    {
        await using var scene = await Scene.Start(pc: 2, project: 1);
        var first = await scene.Launch();
        Assert.Equal((SessionStatus.Running, true), (first.Status, first.UsesSlot));
        var second = await scene.Launch();
        Assert.Equal((SessionStatus.Queued, WaitReason.Project), (second.Status, second.Wait));
        // Quem espera pelo projecto não atrasa outro projecto; depois é o PC que está cheio.
        var other = await scene.Launch("other");
        Assert.Equal(SessionStatus.Running, other.Status);
        var third = await scene.Launch();
        Assert.Equal((SessionStatus.Queued, WaitReason.Pc), (third.Status, third.Wait));

        // Acabado de arrancar, "à espera" ainda não quer dizer que acabou; depois de trabalhar, sim, e liberta o lugar.
        scene.Activity(first.Id, AgentActivity.Waiting);
        await scene.Wait(first.Id, s => s.Activity == AgentActivity.Waiting && s.UsesSlot);
        await scene.StaysQueued(second.Id);
        Assert.Equal(HttpStatusCode.OK, (await scene.Post(third.Id, "front")).StatusCode);
        scene.Activity(first.Id, AgentActivity.Working);
        await scene.Wait(first.Id, s => s.Activity == AgentActivity.Working);
        scene.Activity(first.Id, AgentActivity.NeedsAttention);
        var started = await scene.Running(third.Id);
        Assert.Null(started.Wait);
        await scene.StaysQueued(second.Id);

        // O utilizador responde: o primeiro continua, mesmo acima do limite, mas ninguém novo entra.
        scene.Activity(first.Id, AgentActivity.Working);
        await scene.Wait(first.Id, s => s.UsesSlot);
        await scene.Post(third.Id, "stop");
        await scene.Wait(third.Id, s => s.Status == SessionStatus.Ended && !s.UsesSlot);
        await scene.StaysQueued(second.Id);
        // Subir o limite solta a fila.
        Assert.Equal(HttpStatusCode.OK, (await scene.Hub.Http.PutAsJsonAsync($"{scene.Api}/limit?project=demo", new { max = 2 })).StatusCode);
        await scene.Wait(second.Id, s => s.Wait != WaitReason.Project);
        Assert.Equal(HttpStatusCode.OK, (await scene.Hub.Http.PutAsJsonAsync($"{scene.Api}/limit", new { max = 3 })).StatusCode);
        await scene.Running(second.Id);
        var team = await scene.Hub.WaitForTeam(t => t.AgentLimit == 3);
        Assert.Equal([2, 1], team.Projects.OrderBy(p => p.Id).Select(p => p.AgentLimit));
        Assert.Equal(HttpStatusCode.BadRequest, (await scene.Hub.Http.PutAsJsonAsync($"{scene.Api}/limit", new { max = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Hub.Http.PutAsJsonAsync($"{scene.Api}/limit?project=missing", new { max = 2 })).StatusCode);
    }

    [Fact]
    public async Task The_queue_can_be_cancelled_survives_a_restart_and_reports_failures()
    {
        await using var scene = await Scene.Start(pc: 1, project: 5);
        var first = await scene.Launch();
        var cancelled = await scene.Launch();
        var kept = await scene.Launch();
        var broken = await scene.Launch("other");
        Assert.Equal(HttpStatusCode.OK, (await scene.Post(cancelled.Id, "stop")).StatusCode);
        await scene.Hub.WaitForTeam(t => t.Sessions.All(s => s.Id != cancelled.Id));
        Assert.False(Directory.Exists(Path.Combine(scene.Options.SessionsDir, cancelled.Id)));
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Post(cancelled.Id, "front")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await scene.Post(first.Id, "front")).StatusCode);

        await scene.Runner!.DisposeAsync();
        // O projecto deixa de existir enquanto a sessão espera.
        Directory.Delete(Path.Combine(scene.Options.DataRoot, "projects", "other"), true);
        scene.Runner = null;
        scene.Runner = await TestRunner.Start(scene.Hub, scene.Pair, scene.Options);
        await scene.Hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        await scene.StaysQueued(kept.Id);

        await scene.Post(first.Id, "stop");
        await scene.Running(kept.Id);
        await scene.Post(kept.Id, "stop");
        var failed = await scene.Wait(broken.Id, s => s.Status == SessionStatus.Failed);
        Assert.Equal((ErrorCodes.ProjectNotFound, null), (failed.Error, failed.Wait));
    }

    [Fact]
    public async Task An_agent_can_be_stopped_while_it_is_starting()
    {
        await using var scene = await Scene.Start(pc: 1, project: 1);
        var first = await scene.Launch();
        var next = await scene.Launch();
        await scene.Post(first.Id, "stop");
        // Pede para parar no instante em que a fila o lança, antes de a interface o ver a correr.
        var file = Path.Combine(scene.Options.SessionsDir, next.Id, "session.json");
        for (var end = DateTime.UtcNow.AddSeconds(15); DateTime.UtcNow < end; await Task.Delay(5))
        {
            try
            {
                if (JsonSerializer.Deserialize<StoredSession>(File.ReadAllText(file))!.Info.Status == SessionStatus.Running) break;
            }
            catch (IOException)
            {
                // A ser escrito.
            }
        }
        Assert.Equal(HttpStatusCode.OK, (await scene.Post(next.Id, "stop")).StatusCode);
        await scene.Wait(next.Id, s => s.Status == SessionStatus.Ended);
    }

    [Fact]
    public async Task An_account_is_shared_by_every_pc_without_telling_whose_it_is()
    {
        await using var scene = await Scene.Start(pc: 5, project: 5, account: 1);
        var first = await scene.Launch();
        Assert.Matches("^[0-9A-F]{16}$", first.Account);
        var second = await scene.Launch();
        Assert.Equal((SessionStatus.Queued, WaitReason.Account), (second.Status, second.Wait));
        Assert.Equal(HttpStatusCode.OK, (await scene.Hub.Http.PutAsJsonAsync($"/api/account-limits/{first.Account}", new { max = 2 })).StatusCode);
        await scene.Running(second.Id);
        var limits = await scene.Hub.Http.GetFromJsonAsync<JsonElement>("/api/account-limits");
        Assert.Equal((1, 2), (limits.GetProperty("default").GetInt32(), limits.GetProperty("accounts").GetProperty(first.Account!).GetInt32()));
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Hub.Http.PutAsJsonAsync("/api/account-limits/someone@example.com", new { max = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await scene.Hub.NewClient().GetAsync("/api/account-limits")).StatusCode);

        // Outro PC com a mesma conta.
        var registry = scene.Hub.Services.GetRequiredService<TeamRegistry>();
        Assert.False(registry.Reserve(first.Account!, "elsewhere", 2));
        Assert.True(registry.Reserve(first.Account!, "elsewhere", 3));
        // O mesmo pedido outra vez não ocupa dois lugares, mas outro já não cabe.
        Assert.True(registry.Reserve(first.Account!, "elsewhere", 3));
        Assert.False(registry.Reserve(first.Account!, "one more", 3));
        Assert.True(registry.Reserve("another account", "one more", 1));
    }

    [Fact]
    public void Usage_is_kept_for_some_days_and_damaged_files_do_not_remove_the_limits()
    {
        var folder = Directory.CreateTempSubdirectory("orchestrator-usage-").FullName;
        try
        {
            var options = new RunnerOptions { StateDir = folder, UsageDays = 3 };
            var today = new DateOnly(2026, 3, 10);
            var history = new UsageHistory(options);
            foreach (var back in new[] { 4, 2, 1, 0 }) history.Save(new DailyUsage(today.AddDays(-back), [], [new ProjectUsage("demo", back, new TokenUsage())]));
            history.Save(new DailyUsage(today, [], []));
            Assert.Equal([today.AddDays(-1), today.AddDays(-2)], new UsageHistory(options).Before(today).Select(d => d.Day));

            new AgentLimits(options).Set("demo", 7);
            var limits = new AgentLimits(options);
            Assert.Equal((3, 7, 2), (limits.Pc, limits.Project("demo"), limits.Project("other")));
            File.WriteAllText(options.LimitsFile, "{ broken");
            limits = new AgentLimits(options);
            Assert.Equal((3, 2), (limits.Pc, limits.Project("demo")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
