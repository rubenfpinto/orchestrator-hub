using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Orchestrator.Contracts;
using Orchestrator.Hub.Auth;
using Orchestrator.Hub.Data;
using Orchestrator.Hub.Push;

namespace Orchestrator.Hub.Teams;

/// <summary>Ponto de ligação dos PCs. Cada runner só fala em nome da equipa do seu próprio token.</summary>
[Authorize(AuthenticationSchemes = RunnerAuthentication.Scheme_)]
public sealed class RunnerHub(TeamRegistry registry, HubDb db, IHubContext<AppHub, IAppClient> app, PushQueue push, RunnerConnections connections, IOptions<HubOptions> options) : Hub<IRunnerClient>, IRunnerHub
{
    private Guid TeamId => Guid.Parse(Context.User!.FindFirst(RunnerAuthentication.TeamClaim)!.Value);

    public override async Task OnConnectedAsync()
    {
        connections.Add(Context);
        registry.Connected(TeamId, Context.ConnectionId);
        await Touch();
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        if (registry.Disconnected(TeamId, Context.ConnectionId)) await Touch();
        await base.OnDisconnectedAsync(exception);
    }

    public async Task PublishSnapshot(RunnerSnapshot snapshot)
    {
        registry.SetSnapshot(TeamId, snapshot);
        await Touch();
    }

    public async Task SessionChanged(SessionInfo session)
    {
        var previous = registry.SetSession(TeamId, session);
        var team = await Broadcast();
        if (team is not null && Notifications.For(team, previous, session) is { } notification) push.Enqueue(notification);
    }

    public async Task<bool> ReserveAccount(string account, string sessionId)
    {
        var limit = await db.AccountLimits.AsNoTracking().FirstOrDefaultAsync(l => l.Account == account);
        return registry.Reserve(account, sessionId, limit?.Max ?? options.Value.AgentsPerAccount);
    }

    public Task TerminalOutput(string sessionId, long seq, string data) =>
        app.Clients.Group(AppHub.TerminalGroup(TeamId, sessionId)).TerminalOutput(TeamId, sessionId, seq, data);

    private async Task Touch()
    {
        var id = TeamId;
        await db.Teams.Where(t => t.Id == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastSeenAt, DateTime.UtcNow));
        await Broadcast();
    }

    private async Task<Team?> Broadcast()
    {
        var id = TeamId;
        var team = await db.Teams.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);
        if (team is not null) await app.Clients.All.TeamChanged(registry.View(team));
        return team;
    }
}
