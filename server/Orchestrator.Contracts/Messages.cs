using System.Text.Json.Serialization;

namespace Orchestrator.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<SessionKind>))]
public enum SessionKind { Task, Free, Detail, Integrate, Login, Organize, Review, Manager }

[JsonConverter(typeof(JsonStringEnumConverter<SessionStatus>))]
public enum SessionStatus { Running, Ended, Interrupted, Failed, Queued }

/// <summary>O que impede uma sessão de sair da fila. Hub = falta a confirmação do Hub; Folder = a pasta do projecto está com outra task.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WaitReason>))]
public enum WaitReason { Pc, Project, Account, Hub, Folder }

[JsonConverter(typeof(JsonStringEnumConverter<BoardColumn>))]
public enum BoardColumn { Todo, Doing, Review, Done }

/// <summary>Uma task no quadro.</summary>
/// <param name="Branch">Null = ainda não começou, ou não tem branch próprio.</param>
/// <param name="Started">Está com a pasta do projecto. False em Doing = está na fila.</param>
public sealed record BoardCard(string File, string Id, string Title, BoardColumn Column, string? Branch, string? BaseBranch, bool Started, DateTimeOffset MovedAt);

/// <param name="Base">Null = é um branch do utilizador, e não de uma task.</param>
public sealed record TaskBranch(string Name, string? Base);

public static class Limits
{
    /// <summary>O máximo que se pode escolher para qualquer limite.</summary>
    public const int Highest = 50;
}

/// <summary>Proposed = à espera da aprovação do utilizador; só com Approved é que o gestor lança agentes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PlanStatus>))]
public enum PlanStatus { Proposed, Approved, Stopped, Complete }

/// <summary>Waiting = o agente parou sem acabar. Done = acabou, e a task espera pela integração; Completed = foi integrada.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PlanStepState>))]
public enum PlanStepState { Pending, Queued, Running, Waiting, Done, Completed, Failed }

/// <param name="Kind">Task ou Review.</param>
/// <param name="TaskFile">Null = a task ainda não existe: o ficheiro só é escrito quando o passo arrancar.</param>
/// <param name="NewTask">A task foi proposta pelo gestor; o texto está em PlanDetail.</param>
/// <param name="Parallel">Pode correr ao mesmo tempo que o passo anterior, na mesma pasta e no mesmo branch.</param>
public sealed record PlanStep(int Number, SessionKind Kind, string? TaskFile, string Title, bool NewTask, string? Role, string? Model, string? Effort, bool Parallel,
    PlanStepState State = PlanStepState.Pending, string? SessionId = null);

/// <summary>O plano do gestor de um projecto. A aprovação vale só para este Id: cada proposta tem um novo.</summary>
/// <param name="Integrate">A task que o gestor pede para concluir.</param>
public sealed record ManagerPlan(string Id, PlanStatus Status, string Summary, IReadOnlyList<PlanStep> Steps, DateTimeOffset At, string? Integrate = null);

/// <param name="NewTasks">O texto das tasks novas, pelo número do passo.</param>
public sealed record PlanDetail(ManagerPlan Plan, IReadOnlyDictionary<int, string> NewTasks);

/// <summary>O que o gestor espera do utilizador.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ManagerRequest>))]
public enum ManagerRequest { Plan, Integration }

/// <summary>O que o agente está a fazer. Unknown = o agente não tem hooks ou ainda não deu sinal.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AgentActivity>))]
public enum AgentActivity { Unknown, Working, NeedsAttention, Waiting }

public sealed record ProjectInfo(string Id, string Name, bool Archived, int TaskCount, string? DefaultAgent, string? DefaultProfile, int AgentLimit = 0,
    IReadOnlyList<TaskInfo>? ReadyTasks = null, IReadOnlyList<BoardCard>? Board = null, ManagerPlan? Plan = null);

public sealed record TaskInfo(string File, string Id, string Title, string Status, string Priority, string Type);

/// <param name="Categories">Categorias de instruções que se podem escolher, como "stacks/dotnet".</param>
public sealed record ProjectDetail(
    string Id, string? Branch, string? Context, string? Roadmap, IReadOnlyList<TaskInfo> Tasks,
    IReadOnlyList<string> Categories, IReadOnlyList<string> DefaultCategories, int TasksPerPage);

/// <summary>O que se escolheu da última vez que se lançou uma task.</summary>
/// <param name="Role">Null = o predefinido; "" = sem papel.</param>
public sealed record TaskChoice(string Agent, string Profile, string? Model, string? Effort, IReadOnlyList<string>? Categories, string? Role = null);

/// <summary>Um papel que se pode dar a um agente.</summary>
/// <param name="Model">Null = o da conta.</param>
/// <param name="CanEdit">False: sem as ferramentas de edição, nos agentes que o permitem.</param>
/// <param name="DefaultFor">O tipo de sessão em que é usado se não se escolher outro.</param>
public sealed record RoleInfo(string Id, string Name, string? Model, string? Effort, bool CanEdit, SessionKind? DefaultFor = null);

/// <param name="Version">Muda com o conteúdo: impede que se grave por cima do que não se viu.</param>
/// <param name="CanRestore">É diferente do que vem com o programa.</param>
public sealed record RoleDetail(RoleInfo Role, string Instructions, string Version, bool CanRestore);

public sealed record RoleChange(string Name, string? Model, string? Effort, bool CanEdit, string Instructions, string Version);

public sealed record TaskDetail(TaskInfo Task, string Body, TaskChoice? LastChoice = null, TaskChoice? LastReviewChoice = null);

/// <param name="Account">Identifica a conta sem dizer qual é; o mesmo em todos os PCs. Null = ainda não se sabe.</param>
public sealed record ProfileInfo(string Id, string Label, string? Account = null);

/// <param name="CanAddProfiles">O agente permite separar contas por pasta de login.</param>
/// <param name="CanDenyTools">Dá para lhe tirar as ferramentas de edição; aos outros só se pode pedir.</param>
public sealed record AgentInfo(
    string Id, string Label, IReadOnlyList<string> Models, IReadOnlyList<string> Efforts, IReadOnlyList<ProfileInfo> Profiles,
    string? DefaultProfile = null, bool CanAddProfiles = false, bool CanDenyTools = false);

/// <summary>A conta com que um perfil está ligado. LoggedIn null = não se conseguiu saber.</summary>
public sealed record AccountInfo(string Agent, string Profile, bool? LoggedIn, string? Email = null, string? Organization = null, string? Plan = null);

/// <summary>Cópia isolada (git worktree) em que uma sessão trabalha, num branch próprio.</summary>
public sealed record IsolatedCopy(string Branch, string BaseBranch, DateTimeOffset? MergedAt = null, bool Removed = false);

/// <summary>
/// O que falta integrar de uma cópia. Files tem uma linha por ficheiro, no formato do "git diff --name-status".
/// MainBusy é o título de uma sessão que esteja a trabalhar no repositório principal.
/// </summary>
public sealed record CopyDetail(
    bool Exists,
    IReadOnlyList<string> Commits,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Uncommitted,
    string? MainBranch,
    bool MainHasChanges,
    string? MainBusy);

/// <summary>
/// Tokens gastos. Input não inclui o que veio da cache. Context é o tamanho do contexto na última resposta.
/// </summary>
public sealed record TokenUsage(long Input = 0, long CacheWrite = 0, long CacheRead = 0, long Output = 0, int Responses = 0, long Context = 0, string? Model = null)
{
    /// <summary>Soma os gastos; o contexto e o modelo não se somam.</summary>
    public TokenUsage Add(TokenUsage other) => new(
        Input + other.Input, CacheWrite + other.CacheWrite, CacheRead + other.CacheRead, Output + other.Output, Responses + other.Responses);
}

public sealed record ProfileUsage(string Agent, string Profile, int Conversations, TokenUsage Tokens);

public sealed record ProjectUsage(string ProjectId, int Conversations, TokenUsage Tokens);

/// <param name="Role">"" = sem papel.</param>
public sealed record RoleUsage(string Role, int Conversations, TokenUsage Tokens);

/// <summary>Tokens gastos num dia (à hora do PC) pelas sessões lançadas aqui, por perfil, por projecto e por papel.</summary>
public sealed record DailyUsage(DateOnly Day, IReadOnlyList<ProfileUsage> Profiles, IReadOnlyList<ProjectUsage>? Projects = null, IReadOnlyList<RoleUsage>? Roles = null);

/// <summary>De onde vem a lista de modelos: catálogo da conta, o próprio agente, ou o agents.json.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ModelSource>))]
public enum ModelSource { Catalog, Agent, Configuration }

/// <summary>Onde está definido um valor predefinido.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SettingOrigin>))]
public enum SettingOrigin { Environment, OrchestratorProject, RepositoryLocal, Repository, Profile, Recommended }

/// <param name="ForModel">Está definido só para este modelo.</param>
public sealed record DefaultValue(string Value, SettingOrigin From, bool ForModel = false, string? Label = null);

/// <param name="Efforts">Vazio = não se sabe; valem os do agente.</param>
public sealed record ModelOption(string Value, string Label, bool Older, string? Note, IReadOnlyList<string> Efforts, DefaultValue? DefaultEffort);

/// <summary>DefaultModel null = quem escolhe é o agente.</summary>
public sealed record ModelList(ModelSource Source, IReadOnlyList<ModelOption> Models, DefaultValue? DefaultModel, DefaultValue? DefaultEffort);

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
    /// <summary>Null = sem papel.</summary>
    public string? Role { get; init; }
    public SessionStatus Status { get; init; }
    public AgentActivity Activity { get; init; }
    public string? ActivityMessage { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public int? ExitCode { get; init; }
    public string? Error { get; init; }
    public bool CanResume { get; init; }
    /// <summary>Null = trabalha no repositório principal.</summary>
    public IsolatedCopy? Copy { get; init; }
    /// <summary>De toda a conversa, incluindo antes de ser retomada. Null = o agente não o indica.</summary>
    public TokenUsage? Usage { get; init; }
    /// <summary>A conversa pode ser lida, e não só vista no terminal.</summary>
    public bool HasChat { get; init; }
    /// <summary>O pedido do agente que espera por resposta; ActivityMessage resume-o.</summary>
    public string? RequestId { get; init; }
    /// <summary>A conta que gasta, como em ProfileInfo.</summary>
    public string? Account { get; init; }
    /// <summary>O branch em que a task trabalha, na pasta do projecto.</summary>
    public string? Branch { get; init; }
    /// <summary>Conta para os limites: está a trabalhar, e não à espera do utilizador.</summary>
    public bool UsesSlot { get; init; }
    /// <summary>Só no gestor: o que tem por aprovar.</summary>
    public ManagerRequest? Asks { get; init; }
    /// <summary>Só no gestor: há agentes do plano a trabalhar, e é avisado quando houver novidades.</summary>
    public bool WaitsForAgents { get; init; }
    /// <summary>Só na fila: porque espera, e a ordem (menor = primeiro).</summary>
    public WaitReason? Wait { get; init; }
    public long? QueueOrder { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<FileChange>))]
public enum FileChange { Added, Modified, Deleted }

/// <param name="Path">Relativo à pasta do projecto, com barras /.</param>
/// <param name="Added">Linhas; null = não se contam (binário, ou ainda fora do git).</param>
public sealed record ChangedFile(string Path, FileChange Change, int? Added, int? Removed);

/// <param name="Base">Numa cópia isolada, o branch com que se compara. Null = compara com o último commit.</param>
/// <param name="Hidden">Quantos não se mostram por poderem ter segredos.</param>
/// <param name="More">Há mais do que os que vão aqui.</param>
public sealed record ProjectChanges(string? Branch, string? Base, IReadOnlyList<ChangedFile> Files, int Hidden, bool More);

public sealed record FileEntry(string Name, bool IsFolder);

public sealed record FolderContent(IReadOnlyList<FileEntry> Entries, int Hidden, bool More);

[JsonConverter(typeof(JsonStringEnumConverter<FileProblem>))]
public enum FileProblem { Binary, TooLarge }

/// <summary>O conteúdo de um ficheiro ou as suas alterações. Text null = não se mostra, pela razão em Problem.</summary>
public sealed record FileText(string? Text, FileProblem? Problem = null);

[JsonConverter(typeof(JsonStringEnumConverter<ChatRole>))]
public enum ChatRole { User, Agent, Tool, Interrupted }

/// <param name="Id">Cresce ao longo da conversa.</param>
/// <param name="Text">De uma ferramenta, uma linha a dizer o que fez.</param>
/// <param name="ToolId">Liga uma ferramenta ao resultado, que chega mais tarde.</param>
/// <param name="Detail">O pedido completo à ferramenta, cortado se for grande.</param>
public sealed record ChatItem(long Id, ChatRole Role, string Text, DateTimeOffset? At, string? ToolId = null, string? Tool = null, string? Detail = null);

public sealed record ChatToolResult(string ToolId, string Text, bool Failed);

/// <summary>Uma parte da conversa. Pede-se a anterior com before = Start e a seguinte com after = End.</summary>
/// <param name="Restarted">A conversa já não é a que se estava a seguir: esta página substitui tudo.</param>
public sealed record ChatPage(long Start, long End, bool HasEarlier, IReadOnlyList<ChatItem> Items, IReadOnlyList<ChatToolResult> Results, bool Restarted = false);

[JsonConverter(typeof(JsonStringEnumConverter<RequestKind>))]
public enum RequestKind { Permission, Question, Plan }

/// <summary>Pela ordem em que se mostram.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RequestPartKind>))]
public enum RequestPartKind { Plan, Command, File, Removed, Added, Description, Other }

public sealed record RequestPart(RequestPartKind Kind, string Text);

public sealed record QuestionOption(string Label, string? Description);

public sealed record RequestQuestion(string Text, IReadOnlyList<QuestionOption> Options, bool Multiple);

/// <summary>O que um agente pede ao utilizador.</summary>
/// <param name="Folder">Onde corre, se não for na pasta de trabalho da sessão.</param>
/// <param name="SessionRules">O que passa a ser permitido com AllowSession; vazio = não se pode.</param>
/// <param name="Complete">False: é grande de mais para se mostrar inteiro, e só se pode permitir no terminal.</param>
public sealed record AgentRequest(
    string Id, RequestKind Kind, string Tool, DateTimeOffset At, string? Folder, IReadOnlyList<RequestPart> Parts,
    IReadOnlyList<RequestQuestion> Questions, IReadOnlyList<string> SessionRules, bool Complete);

[JsonConverter(typeof(JsonStringEnumConverter<RequestChoice>))]
public enum RequestChoice { AllowOnce, AllowSession, Refuse, Reply }

/// <param name="Answers">Só para Reply: a resposta a cada pergunta.</param>
/// <param name="Message">Só para Refuse: o que fazer em vez disso.</param>
public sealed record RequestAnswer(RequestChoice Choice, IReadOnlyDictionary<string, string>? Answers = null, string? Message = null);

/// <summary>Tudo o que o Hub precisa de saber sobre um PC. Não inclui caminhos nem credenciais.</summary>
/// <param name="System">Windows, Linux ou macOS. Null = um runner anterior a este campo.</param>
public sealed record RunnerSnapshot(
    string MachineName,
    string Version,
    IReadOnlyList<ProjectInfo> Projects,
    IReadOnlyList<AgentInfo> Agents,
    IReadOnlyList<SessionInfo> Sessions,
    DailyUsage? Usage = null,
    int AgentLimit = 0,
    IReadOnlyList<DailyUsage>? UsageBefore = null,
    int LaunchDelaySeconds = 0,
    IReadOnlyList<RoleInfo>? Roles = null,
    string? System = null);

/// <param name="Isolated">Trabalha numa cópia isolada, num branch novo.</param>
/// <param name="Categories">Null = as predefinidas do projecto.</param>
/// <param name="Parallel">Não espera que a pasta do projecto fique livre: partilha o branch da task que lá está.</param>
/// <param name="Role">Null = o predefinido para o tipo de sessão; "" = sem papel. Dá o modelo e o effort que não forem escolhidos.</param>
/// <param name="IntegrateSessionId">Só para Integrate: a sessão cuja cópia se integra.</param>
public sealed record StartSessionRequest(
    string ProjectId,
    SessionKind Kind,
    string Agent,
    string Profile,
    string? TaskFile = null,
    string? Model = null,
    string? Effort = null,
    bool Isolated = false,
    string? IntegrateSessionId = null,
    IReadOnlyList<string>? Categories = null,
    bool Parallel = false,
    string? Role = null);

/// <summary>O que se ia lançar, sem lançar nada. Os caminhos do PC vão abreviados.</summary>
/// <param name="Parts">Os ficheiros de onde vêm as instruções, pela ordem.</param>
/// <param name="Copy">A cópia isolada que se ia criar.</param>
public sealed record LaunchPreview(string Command, string FirstMessage, string Instructions, IReadOnlyList<string> Parts, IsolatedCopy? Copy, TaskBranch? Branch = null, string? Role = null);

/// <summary>Conteúdo do terminal até Seq. As mensagens com Seq menor ou igual já estão incluídas.</summary>
public sealed record TerminalSnapshot(string Data, long Seq, bool Live);

/// <summary>Resposta de um comando. ErrorCode é estável, para a interface o traduzir; Detail é informação extra.</summary>
public sealed record CommandResult<T>(T? Value, string? ErrorCode = null, string? Detail = null);

public sealed record PairRequest(string Code, string MachineName);

public sealed record PairResponse(string TeamId, string Token);

public static class ErrorCodes
{
    public const string ProjectNotFound = "project_not_found";
    public const string ProjectExists = "project_exists";
    public const string ProjectFolderMissing = "project_folder_missing";
    public const string NotQueued = "not_queued";
    public const string FilesNeedGit = "files_need_git";
    public const string FileNotFound = "file_not_found";
    public const string TaskNotFound = "task_not_found";
    public const string TaskNotStarted = "task_not_started";
    public const string TaskHasAgent = "task_has_agent";
    public const string TaskConflict = "task_conflict";
    public const string TaskMergeFailed = "task_merge_failed";
    public const string TaskBranchNotCurrent = "task_branch_not_current";
    public const string FolderHasChanges = "folder_has_changes";
    public const string TaskNotReady = "task_not_ready";
    public const string AgentNotFound = "agent_not_found";
    public const string ProfilesNotSupported = "profiles_not_supported";
    public const string CategoryNotFound = "category_not_found";
    public const string InstructionsMissing = "instructions_missing";
    public const string RoleNotFound = "role_not_found";
    public const string RoleChanged = "role_changed";
    public const string ManagerNotSupported = "manager_not_supported";
    public const string PlanChanged = "plan_changed";
    public const string AgentNotInstalled = "agent_not_installed";
    public const string SessionNotFound = "session_not_found";
    public const string SessionRunning = "session_running";
    public const string RequestClosed = "request_closed";
    public const string ChatNotAvailable = "chat_not_available";
    public const string CannotResume = "cannot_resume";
    public const string NotARepository = "not_a_repository";
    public const string NotOnABranch = "not_on_a_branch";
    public const string TaskNotCommitted = "task_not_committed";
    public const string CopyNotFound = "copy_not_found";
    public const string CopyBusy = "copy_busy";
    public const string CopyHasWork = "copy_has_work";
    public const string MainOnAnotherBranch = "main_on_another_branch";
    public const string MainHasChanges = "main_has_changes";
    public const string MergeConflict = "merge_conflict";
    public const string MergeFailed = "merge_failed";
    public const string InvalidRequest = "invalid_request";
    public const string RunnerError = "runner_error";
    public const string TeamOffline = "team_offline";
    public const string TeamTimeout = "team_timeout";
}
