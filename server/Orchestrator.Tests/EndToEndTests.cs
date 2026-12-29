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
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private sealed class TestRunner : IAsyncDisposable
    {
        private readonly HubLink _link;
        private readonly SessionManager _sessions;
        public RunnerOptions Options { get; }

        private TestRunner(RunnerOptions options, Pairing pairing)
        {
            Options = options;
            var data = new LocalData(options);
            _sessions = new SessionManager(options, data, new Prompts(data), NullLogger<SessionManager>.Instance);
            _link = new HubLink(pairing, options, data, _sessions, NullLogger<HubLink>.Instance);
        }

        public static async Task<TestRunner> Start(TestHub hub, PairResponse team)
        {
            var root = Path.Combine(hub.Folder, "local");
            var repo = Path.Combine(hub.Folder, "repo");
            void Write(string path, string text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
            Write(Path.Combine(repo, "docs", "CONTEXT.md"), "# Demo");
            Write(Path.Combine(repo, "docs", "tasks", "001-ready.md"), "---\nid: 001\ntitle: Ready task\nstatus: pronta # comment\n---\nBody");
            Write(Path.Combine(repo, "docs", "tasks", "002-idea.md"), "# Just an idea");
            Write(Path.Combine(root, "settings.json"), """{ "docsDirs": ["docs", ""], "envRemove": ["ORCH_TEST_SECRET"] }""");
            Write(Path.Combine(root, "global", "core.md"), "# Core rules");
            Write(Path.Combine(root, "projects", "demo", "project.json"), JsonSerializer.Serialize(new { name = "Demo", repoPath = repo }));
            Write(Path.Combine(root, "agents.json"), JsonSerializer.Serialize(new
            {
                agents = new
                {
                    fake = new
                    {
                        label = "Fake", command = "cmd", systemPrompt = "firstMessage", sessionId = "preset",
                        args = new { launch = new[] { new[] { "/k", "echo ready-%ORCH_TEST_SECRET%-%FAKE_HOME%" } }, resume = new[] { new[] { "/k", "echo resumed" } } },
                        configDirEnv = "FAKE_HOME",
                        profiles = new { @default = new { label = "Default", configDir = "profile-a" } },
                    },
                },
            }));
            var options = new RunnerOptions { DataRoot = root, StateDir = Path.Combine(hub.Folder, "state"), ActivityPollMilliseconds = 100 };
            var runner = new TestRunner(options, new Pairing(hub.Url, team.TeamId, team.Token));
            await runner._link.StartAsync(default);
            return runner;
        }

        public async ValueTask DisposeAsync()
        {
            await _link.StopAsync(default);
            _link.Dispose();
            _sessions.Dispose();
        }
    }

    private static async Task<TeamView> WaitForTeam(TestHub hub, Func<TeamView, bool> condition)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (true)
        {
            var teams = await hub.Http.GetFromJsonAsync<List<TeamView>>("/api/teams", timeout.Token);
            if (teams!.FirstOrDefault(condition) is { } team) return team;
            await Task.Delay(50, timeout.Token);
        }
    }

    /// <summary>Junta o conteúdo do terminal como o browser: retrato inicial mais os pedaços com Seq maior.</summary>
    private sealed class TerminalReader
    {
        private readonly StringBuilder _text = new();
        private readonly List<(long Seq, string Data)> _early = [];
        private long _last = -1;

        public void Output(long seq, string data)
        {
            lock (_text)
            {
                if (_last < 0) _early.Add((seq, data));
                else if (seq > _last) (_, _last) = (_text.Append(data), seq);
            }
        }

        public void Begin(TerminalSnapshot snapshot)
        {
            lock (_text)
            {
                _text.Append(snapshot.Data);
                _last = snapshot.Seq;
                foreach (var (seq, data) in _early.Where(e => e.Seq > snapshot.Seq)) (_, _last) = (_text.Append(data), seq);
            }
        }

        public async Task WaitFor(string expected)
        {
            for (var end = DateTime.UtcNow + Timeout; DateTime.UtcNow < end; await Task.Delay(50))
                lock (_text)
                    if (_text.ToString().Contains(expected)) return;
            throw new TimeoutException($"\"{expected}\" not found in: {_text}");
        }
    }

    [Fact]
    public async Task Session_runs_remotely_from_start_to_resume()
    {
        Environment.SetEnvironmentVariable("ORCH_TEST_SECRET", "leaked");
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        await using var runner = await TestRunner.Start(hub, pair);

        var team = await WaitForTeam(hub, t => t.Online && t.Projects.Count == 1 && t.Agents.Count == 1);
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
        var waiting = await WaitForTeam(hub, t => t.Sessions.Any(s => s.Activity == AgentActivity.NeedsAttention));
        Assert.Equal("Permission needed", waiting.Sessions[0].ActivityMessage);

        await browser.InvokeAsync(nameof(AppHub.SendInput), team.Id, session.Id, "exit 3\r");
        var ended = await WaitForTeam(hub, t => t.Sessions.Any(s => s.Id == session.Id && s.Status == SessionStatus.Ended));
        Assert.Equal(3, ended.Sessions[0].ExitCode);

        var log = await browser.InvokeAsync<CommandResult<TerminalSnapshot>>(nameof(AppHub.OpenTerminal), team.Id, session.Id);
        Assert.False(log.Value!.Live);
        Assert.Contains("42ol\u00e1", log.Value.Data);

        var resumed = await hub.Http.PostAsync($"/api/teams/{team.Id}/sessions/{session.Id}/resume", null);
        resumed.EnsureSuccessStatusCode();
        var second = (await resumed.Content.ReadFromJsonAsync<SessionInfo>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await hub.Http.PostAsync($"/api/teams/{team.Id}/sessions/{session.Id}/resume", null)).StatusCode);
        (await hub.Http.PostAsync($"/api/teams/{team.Id}/sessions/{second.Id}/stop", null)).EnsureSuccessStatusCode();
        await WaitForTeam(hub, t => t.Sessions.Any(s => s.Id == second.Id && s.Status == SessionStatus.Ended));
    }

    [Fact]
    public async Task Offline_team_is_shown_as_offline_and_rejects_commands()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        var runner = await TestRunner.Start(hub, pair);
        await WaitForTeam(hub, t => t.Online && t.Projects.Count == 1);
        await runner.DisposeAsync();

        var team = await WaitForTeam(hub, t => !t.Online);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await hub.Http.GetAsync($"/api/teams/{team.Id}/projects/demo")).StatusCode);
    }
}
