namespace Orchestrator.Contracts;

/// <summary>Comandos que o Hub pode pedir a um runner. É a lista completa: o runner não aceita mais nada.</summary>
public interface IRunnerClient
{
    Task<CommandResult<ProjectDetail>> GetProject(string projectId, CancellationToken cancellationToken);
    Task<CommandResult<TaskDetail>> GetTask(string projectId, string taskFile, CancellationToken cancellationToken);
    Task<CommandResult<SessionInfo>> StartSession(StartSessionRequest request, CancellationToken cancellationToken);
    Task<CommandResult<SessionInfo>> ResumeSession(string sessionId, CancellationToken cancellationToken);
    Task<CommandResult<SessionInfo>> StopSession(string sessionId, CancellationToken cancellationToken);
    Task<CommandResult<TerminalSnapshot>> AttachTerminal(string sessionId, CancellationToken cancellationToken);
    Task DetachTerminal(string sessionId);
    Task SendInput(string sessionId, string data);
    Task ResizeTerminal(string sessionId, int columns, int rows);
}

/// <summary>Mensagens que um runner envia ao Hub.</summary>
public interface IRunnerHub
{
    Task PublishSnapshot(RunnerSnapshot snapshot);
    Task SessionChanged(SessionInfo session);
    Task TerminalOutput(string sessionId, long seq, string data);
}

public static class HubRoutes
{
    public const string Runner = "/hubs/runner";
    public const string App = "/hubs/app";
    public const string Pair = "/api/runners/pair";
}
