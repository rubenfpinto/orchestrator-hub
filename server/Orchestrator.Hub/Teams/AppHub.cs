using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Orchestrator.Contracts;

namespace Orchestrator.Hub.Teams;

/// <summary>Mensagens que o Hub envia ao browser.</summary>
public interface IAppClient
{
    Task TeamChanged(TeamView team);
    Task TeamRemoved(Guid teamId);
    Task TerminalOutput(Guid teamId, string sessionId, long seq, string data);
}

/// <summary>Que browsers estão a ver cada terminal. O PC só envia a saída enquanto alguém estiver a ver.</summary>
public sealed class TerminalViewers
{
    private readonly ConcurrentDictionary<(Guid Team, string Session), HashSet<string>> _viewers = new();

    public void Add(Guid team, string session, string connection)
    {
        var set = _viewers.GetOrAdd((team, session), _ => []);
        lock (set) set.Add(connection);
    }

    /// <summary>True se era o último a ver.</summary>
    public bool Remove(Guid team, string session, string connection)
    {
        if (!_viewers.TryGetValue((team, session), out var set)) return false;
        lock (set) return set.Remove(connection) && set.Count == 0;
    }

    public IEnumerable<(Guid Team, string Session)> Of(string connection) =>
        _viewers.Where(v => { lock (v.Value) return v.Value.Contains(connection); }).Select(v => v.Key).ToList();
}

[Authorize]
public sealed class AppHub(TeamRegistry registry, TerminalViewers viewers) : Hub<IAppClient>
{
    private const int MaxInput = 100_000;

    public static string TerminalGroup(Guid teamId, string sessionId) => $"terminal:{teamId}:{sessionId}";

    public async Task<CommandResult<TerminalSnapshot>> OpenTerminal(Guid teamId, string sessionId)
    {
        // Entra no grupo antes de pedir o conteúdo: o que chegar entretanto traz um Seq que o browser compara com o do retrato.
        await Groups.AddToGroupAsync(Context.ConnectionId, TerminalGroup(teamId, sessionId));
        viewers.Add(teamId, sessionId, Context.ConnectionId);
        return await registry.Send(teamId, (runner, ct) => runner.AttachTerminal(sessionId, ct));
    }

    public async Task CloseTerminal(Guid teamId, string sessionId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, TerminalGroup(teamId, sessionId));
        await Leave(teamId, sessionId);
    }

    public async Task SendInput(Guid teamId, string sessionId, string data)
    {
        if (data.Length is 0 or > MaxInput) return;
        if (registry.Client(teamId) is { } runner) await runner.SendInput(sessionId, data);
    }

    public async Task ResizeTerminal(Guid teamId, string sessionId, int columns, int rows)
    {
        if (registry.Client(teamId) is { } runner) await runner.ResizeTerminal(sessionId, columns, rows);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        foreach (var (team, session) in viewers.Of(Context.ConnectionId)) await Leave(team, session);
        await base.OnDisconnectedAsync(exception);
    }

    private async Task Leave(Guid teamId, string sessionId)
    {
        if (viewers.Remove(teamId, sessionId, Context.ConnectionId) && registry.Client(teamId) is { } runner)
            await runner.DetachTerminal(sessionId);
    }
}
