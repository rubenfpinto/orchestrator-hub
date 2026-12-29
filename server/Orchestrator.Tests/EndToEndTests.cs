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
        Assert.Contains("42ol\u00e1", log.Value.Data);

        var resumed = await hub.Http.PostAsync($"/api/teams/{team.Id}/sessions/{session.Id}/resume", null);
        resumed.EnsureSuccessStatusCode();
        var second = (await resumed.Content.ReadFromJsonAsync<SessionInfo>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await hub.Http.PostAsync($"/api/teams/{team.Id}/sessions/{session.Id}/resume", null)).StatusCode);
        (await hub.Http.PostAsync($"/api/teams/{team.Id}/sessions/{second.Id}/stop", null)).EnsureSuccessStatusCode();
        await hub.WaitForTeam(t => t.Sessions.Any(s => s.Id == second.Id && s.Status == SessionStatus.Ended));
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
