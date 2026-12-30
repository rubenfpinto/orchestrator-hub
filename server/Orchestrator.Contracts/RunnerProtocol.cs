namespace Orchestrator.Contracts;

/// <summary>Comandos que o Hub pode pedir a um runner. É a lista completa: o runner não aceita mais nada.</summary>
public interface IRunnerClient
{
    Task<CommandResult<ProjectDetail>> GetProject(string projectId, CancellationToken cancellationToken);
    /// <summary>Nomes das pastas do PC que se podem registar como projecto.</summary>
    Task<CommandResult<IReadOnlyList<string>>> GetProjectFolders(CancellationToken cancellationToken);
    Task<CommandResult<ProjectInfo>> AddProject(string folder, CancellationToken cancellationToken);
    Task<CommandResult<ProjectInfo>> ArchiveProject(string projectId, bool archived, CancellationToken cancellationToken);
    Task<CommandResult<TaskDetail>> GetTask(string projectId, string taskFile, CancellationToken cancellationToken);
    /// <param name="copySessionId">Sessão cuja cópia isolada se quer ver; null = repositório principal. O mesmo nos três seguintes.</param>
    Task<CommandResult<ProjectChanges>> GetChanges(string projectId, string? copySessionId, CancellationToken cancellationToken);
    Task<CommandResult<FileText>> GetFileChanges(string projectId, string? copySessionId, string path, CancellationToken cancellationToken);
    Task<CommandResult<FolderContent>> GetFolder(string projectId, string? copySessionId, string folder, CancellationToken cancellationToken);
    Task<CommandResult<FileText>> GetFile(string projectId, string? copySessionId, string path, CancellationToken cancellationToken);
    Task<CommandResult<ModelList>> GetModels(string projectId, string agent, string profile, CancellationToken cancellationToken);
    Task<CommandResult<LaunchPreview>> PreviewSession(StartSessionRequest request, CancellationToken cancellationToken);
    Task<CommandResult<SessionInfo>> StartSession(StartSessionRequest request, CancellationToken cancellationToken);
    Task<CommandResult<SessionInfo>> ResumeSession(string sessionId, CancellationToken cancellationToken);
    /// <summary>Abre o gestor do projecto: o que está a correr, a última conversa retomada, ou uma nova.</summary>
    /// <param name="fresh">Começa uma conversa nova, se não houver nenhuma aberta.</param>
    Task<CommandResult<SessionInfo>> OpenManager(string projectId, bool fresh, CancellationToken cancellationToken);
    Task<CommandResult<PlanDetail>> GetPlan(string projectId, CancellationToken cancellationToken);
    /// <param name="planId">O que se viu: se o gestor já propôs outro, é recusado. O mesmo no StopPlan.</param>
    Task<CommandResult<ManagerPlan>> ApprovePlan(string projectId, string planId, CancellationToken cancellationToken);
    /// <summary>Nenhum passo novo arranca. Os agentes que já estão a correr continuam.</summary>
    Task<CommandResult<ManagerPlan>> StopPlan(string projectId, string planId, CancellationToken cancellationToken);
    /// <summary>Passa uma sessão para o princípio da fila deste PC.</summary>
    Task<CommandResult<SessionInfo>> MoveSessionToFront(string sessionId, CancellationToken cancellationToken);
    /// <param name="projectId">Null = o limite do PC.</param>
    Task<CommandResult<int>> SetAgentLimit(string? projectId, int max, CancellationToken cancellationToken);
    /// <summary>Muda uma task de coluna sem lançar nenhum agente. Null = tira do quadro; Done = integra o branch e apaga o ficheiro da task.</summary>
    Task<CommandResult<string>> MoveTask(string projectId, string taskFile, BoardColumn? column, CancellationToken cancellationToken);
    /// <summary>Pára o agente, ou tira a sessão da fila.</summary>
    Task<CommandResult<SessionInfo>> StopSession(string sessionId, CancellationToken cancellationToken);
    Task<CommandResult<ChatPage>> GetChat(string sessionId, long? before, long? after, CancellationToken cancellationToken);
    Task<CommandResult<AgentRequest>> GetAgentRequest(string sessionId, string requestId, CancellationToken cancellationToken);
    /// <summary>Devolve o nome da ferramenta que pediu.</summary>
    Task<CommandResult<string>> AnswerAgentRequest(string sessionId, string requestId, RequestAnswer answer, CancellationToken cancellationToken);
    Task<CommandResult<CopyDetail>> GetCopy(string sessionId, CancellationToken cancellationToken);
    Task<CommandResult<SessionInfo>> MergeCopy(string sessionId, CancellationToken cancellationToken);
    Task<CommandResult<SessionInfo>> RemoveCopy(string sessionId, bool force, CancellationToken cancellationToken);
    Task<CommandResult<IReadOnlyList<AccountInfo>>> GetAccounts(bool refresh, CancellationToken cancellationToken);
    Task<CommandResult<SessionInfo>> StartLogin(string agent, string profile, CancellationToken cancellationToken);
    Task<CommandResult<ProfileInfo>> CreateProfile(string agent, string label, CancellationToken cancellationToken);
    Task<CommandResult<ProfileInfo>> RenameProfile(string agent, string profile, string label, CancellationToken cancellationToken);
    Task<CommandResult<ProfileInfo>> SetDefaultProfile(string agent, string profile, CancellationToken cancellationToken);
    Task<CommandResult<RoleDetail>> GetRole(string role, CancellationToken cancellationToken);
    Task<CommandResult<RoleDetail>> SaveRole(string role, RoleChange change, CancellationToken cancellationToken);
    /// <summary>Volta ao papel que vem com o programa.</summary>
    Task<CommandResult<RoleDetail>> RestoreRole(string role, CancellationToken cancellationToken);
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
    /// <summary>Pede um lugar numa conta, que pode estar a ser usada noutros PCs. False = está no limite.</summary>
    Task<bool> ReserveAccount(string account, string sessionId);
    Task TerminalOutput(string sessionId, long seq, string data);
}

public static class HubRoutes
{
    public const string Runner = "/hubs/runner";
    public const string App = "/hubs/app";
    public const string Pair = "/api/runners/pair";
}
