using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Orchestrator.Contracts;
using Orchestrator.Hub.Data;

namespace Orchestrator.Hub.Teams;

public sealed record TeamView(
    Guid Id,
    string Name,
    string MachineName,
    bool Online,
    DateTime? LastSeenAt,
    IReadOnlyList<ProjectInfo> Projects,
    IReadOnlyList<AgentInfo> Agents,
    IReadOnlyList<SessionInfo> Sessions);

/// <summary>Estado em memória de cada PC: a ligação actual e o último retrato que enviou.</summary>
public sealed class TeamRegistry(IHubContext<RunnerHub, IRunnerClient> runners, IOptions<HubOptions> options)
{
    private sealed class State
    {
        public string? ConnectionId;
        public RunnerSnapshot? Snapshot;
    }

    private readonly ConcurrentDictionary<Guid, State> _teams = new();

    private State Get(Guid teamId) => _teams.GetOrAdd(teamId, _ => new State());

    public bool IsOnline(Guid teamId) => _teams.TryGetValue(teamId, out var s) && s.ConnectionId is not null;

    public string? ConnectionOf(Guid teamId) => _teams.TryGetValue(teamId, out var s) ? s.ConnectionId : null;

    public void Connected(Guid teamId, string connectionId)
    {
        var state = Get(teamId);
        lock (state) state.ConnectionId = connectionId;
    }

    /// <summary>False se entretanto o runner já voltou com outra ligação.</summary>
    public bool Disconnected(Guid teamId, string connectionId)
    {
        var state = Get(teamId);
        lock (state)
        {
            if (state.ConnectionId != connectionId) return false;
            state.ConnectionId = null;
            return true;
        }
    }

    public void SetSnapshot(Guid teamId, RunnerSnapshot snapshot)
    {
        var state = Get(teamId);
        lock (state) state.Snapshot = snapshot;
    }

    /// <summary>Actualiza uma sessão e devolve o estado anterior dela (null se é nova).</summary>
    public SessionInfo? SetSession(Guid teamId, SessionInfo session)
    {
        var state = Get(teamId);
        lock (state)
        {
            if (state.Snapshot is null) return null;
            var previous = state.Snapshot.Sessions.FirstOrDefault(s => s.Id == session.Id);
            var sessions = state.Snapshot.Sessions.Where(s => s.Id != session.Id).Prepend(session)
                .OrderByDescending(s => s.CreatedAt).ToList();
            state.Snapshot = state.Snapshot with { Sessions = sessions };
            return previous;
        }
    }

    public void Remove(Guid teamId) => _teams.TryRemove(teamId, out _);

    public TeamView View(Team team)
    {
        var state = Get(team.Id);
        lock (state)
        {
            var s = state.Snapshot;
            return new TeamView(team.Id, team.Name, team.MachineName, state.ConnectionId is not null, team.LastSeenAt,
                s?.Projects ?? [], s?.Agents ?? [], s?.Sessions ?? []);
        }
    }

    /// <summary>Envia um comando ao PC e espera pela resposta, com limite de tempo.</summary>
    public async Task<CommandResult<T>> Send<T>(Guid teamId, Func<IRunnerClient, CancellationToken, Task<CommandResult<T>>> command)
    {
        if (ConnectionOf(teamId) is not { } connectionId) return new(default, ErrorCodes.TeamOffline);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.Value.CommandTimeoutSeconds));
        try
        {
            return await command(runners.Clients.Client(connectionId), timeout.Token);
        }
        catch (OperationCanceledException)
        {
            return new(default, ErrorCodes.TeamTimeout);
        }
        catch (Exception e) when (e is HubException or IOException)
        {
            return new(default, IsOnline(teamId) ? ErrorCodes.RunnerError : ErrorCodes.TeamOffline);
        }
    }

    public IRunnerClient? Client(Guid teamId) => ConnectionOf(teamId) is { } id ? runners.Clients.Client(id) : null;
}
