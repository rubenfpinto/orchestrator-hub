using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace Orchestrator.Hub.Teams;

/// <summary>Ligações abertas dos runners, para as poder cortar quando uma equipa é removida.</summary>
public sealed class RunnerConnections
{
    private readonly ConcurrentDictionary<string, HubCallerContext> _open = new();

    public void Add(HubCallerContext context) => _open[context.ConnectionId] = context;

    public void Remove(string connectionId) => _open.TryRemove(connectionId, out _);

    public void Abort(string connectionId)
    {
        if (_open.TryRemove(connectionId, out var context)) context.Abort();
    }
}
