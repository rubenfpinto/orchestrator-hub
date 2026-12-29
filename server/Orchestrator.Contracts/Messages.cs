using System.Text.Json.Serialization;

namespace Orchestrator.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<SessionKind>))]
public enum SessionKind { Task, Free, Detail }

[JsonConverter(typeof(JsonStringEnumConverter<SessionStatus>))]
public enum SessionStatus { Running, Ended, Interrupted, Failed }

/// <summary>O que o agente está a fazer. Unknown = o agente não tem hooks ou ainda não deu sinal.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AgentActivity>))]
public enum AgentActivity { Unknown, Working, NeedsAttention, Waiting }

public sealed record ProjectInfo(string Id, string Name, bool Archived, int TaskCount, string? DefaultAgent, string? DefaultProfile);

public sealed record TaskInfo(string File, string Id, string Title, string Status, string Priority, string Type);

public sealed record ProjectDetail(string Id, string? Branch, string? Context, string? Roadmap, IReadOnlyList<TaskInfo> Tasks);

public sealed record TaskDetail(TaskInfo Task, string Body);

public sealed record ProfileInfo(string Id, string Label);

public sealed record AgentInfo(string Id, string Label, IReadOnlyList<string> Models, IReadOnlyList<string> Efforts, IReadOnlyList<ProfileInfo> Profiles);

public sealed record SessionInfo
{
    public required string Id { get; init; }
    public required string ProjectId { get; init; }
    public required string ProjectName { get; init; }
    public required string Title { get; init; }
    public required SessionKind Kind { get; init; }
    public string? TaskFile { get; init; }
    public required string Agent { get; init; }
    public required string Profile { get; init; }
    public string? Model { get; init; }
    public string? Effort { get; init; }
    public SessionStatus Status { get; init; }
    public AgentActivity Activity { get; init; }
    public string? ActivityMessage { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public int? ExitCode { get; init; }
    public string? Error { get; init; }
    public bool CanResume { get; init; }
}

/// <summary>Tudo o que o Hub precisa de saber sobre um PC. Não inclui caminhos nem credenciais.</summary>
public sealed record RunnerSnapshot(
    string MachineName,
    string Version,
    IReadOnlyList<ProjectInfo> Projects,
    IReadOnlyList<AgentInfo> Agents,
    IReadOnlyList<SessionInfo> Sessions);

public sealed record StartSessionRequest(
    string ProjectId,
    SessionKind Kind,
    string Agent,
    string Profile,
    string? TaskFile = null,
    string? Model = null,
    string? Effort = null);

/// <summary>Conteúdo do terminal até Seq. As mensagens com Seq menor ou igual já estão incluídas.</summary>
public sealed record TerminalSnapshot(string Data, long Seq, bool Live);

/// <summary>Resposta de um comando. ErrorCode é estável, para a interface o traduzir; Detail é informação extra.</summary>
public sealed record CommandResult<T>(T? Value, string? ErrorCode = null, string? Detail = null);

public sealed record PairRequest(string Code, string MachineName);

public sealed record PairResponse(string TeamId, string Token);

public static class ErrorCodes
{
    public const string ProjectNotFound = "project_not_found";
    public const string ProjectFolderMissing = "project_folder_missing";
    public const string TaskNotFound = "task_not_found";
    public const string TaskNotReady = "task_not_ready";
    public const string AgentNotFound = "agent_not_found";
    public const string AgentNotInstalled = "agent_not_installed";
    public const string SessionNotFound = "session_not_found";
    public const string SessionRunning = "session_running";
    public const string CannotResume = "cannot_resume";
    public const string InvalidRequest = "invalid_request";
    public const string RunnerError = "runner_error";
    public const string TeamOffline = "team_offline";
    public const string TeamTimeout = "team_timeout";
}
