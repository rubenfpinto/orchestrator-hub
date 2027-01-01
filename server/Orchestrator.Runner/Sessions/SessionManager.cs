using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Orchestrator.Contracts;
using Orchestrator.Runner.Hosting;
using Orchestrator.Runner.Terminal;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner.Sessions;

/// <param name="Request">Só na fila: o que se vai lançar.</param>
/// <param name="ReadOnly">Sem as ferramentas de edição, também ao retomar, mesmo que o papel mude entretanto.</param>
/// <summary>O que fica gravado em session.json. A pasta de trabalho e o ID do agente não saem do PC.</summary>
public sealed record StoredSession(SessionInfo Info, string WorkingDirectory, string? AgentSessionId, CopyLocation? Copy = null, StartSessionRequest? Request = null, bool ReadOnly = false);

public sealed partial class SessionManager(RunnerOptions options, LocalData data, Prompts prompts, TaskChoices choices, AgentLimits limits, UsageHistory history, TaskBoard board, ManagerPlans plans, Accounts accounts, ModelCatalog models, Roles roles, HostProgram program, ILogger<SessionManager> log) : IDisposable
{
    private const int Columns = 120, Rows = 30;
    private const int MinColumns = 10, MaxColumns = 500, MinRows = 3, MaxRows = 300;
    private const int MaxValueLength = 100;
    private const int MaxMessageLength = 50_000;
    private const int SubmitMilliseconds = 100;
    /// <summary>Acima disto as instruções vão num ficheiro em vez de irem pela linha de comandos.</summary>
    private const int MaxPromptArgument = 20_000;
    private const string InstructionsFile = "instructions.md";
    private const string AgentSettingsFile = "agent-settings.json";

    private readonly ConcurrentDictionary<string, StoredSession> _sessions = new();
    private readonly ConcurrentDictionary<string, HostConnection> _live = new();
    /// <summary>A arrancar: já aparecem na interface, mas ainda não há a quem pedir que páre.</summary>
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _launching = new();
    private readonly Lock _lock = new();
    /// <summary>Criar, integrar e apagar cópias é uma de cada vez: mexem todas no mesmo repositório.</summary>
    private readonly SemaphoreSlim _copies = new(1, 1);

    private readonly ClaudeUsage _usage = new();
    /// <summary>Sessões que acabaram e a que falta a última leitura dos tokens.</summary>
    private readonly ConcurrentDictionary<string, bool> _lastUsage = new();

    public DailyUsage? UsageToday { get; private set; }
    public IReadOnlyList<DailyUsage> UsageBefore => history.Before(DateOnly.FromDateTime(DateTime.Today));

    public event Action<SessionInfo>? Changed;
    public event Action<string, long, string>? Output;

    private string DirectoryOf(string id) => Path.Combine(options.SessionsDir, id);

    // ---------------------------------------------------------------- estado

    public void Load()
    {
        Directory.CreateDirectory(options.SessionsDir);
        foreach (var directory in Directory.EnumerateDirectories(options.SessionsDir))
        {
            try
            {
                var session = JsonSerializer.Deserialize<StoredSession>(File.ReadAllText(Path.Combine(directory, "session.json")))!;
                _sessions[session.Info.Id] = session;
                if (session.Info.Status != SessionStatus.Running) continue;
                // Os agentes não param com o runner: volta a segui-los, ou regista como acabaram entretanto.
                if (HostFiles.IsAlive(directory))
                {
                    var host = Connect(session.Info.Id);
                    host.Resume();
                    _ = Watch(session.Info.Id, host);
                }
                else Finish(session.Info.Id, HostFiles.ReadExit(directory));
            }
            catch (Exception e) when (e is IOException or JsonException)
            {
                log.LogWarning("Ignoring unreadable session folder {Folder}", Path.GetFileName(directory));
            }
        }
    }

    /// <summary>As mais recentes, e todas as que ainda têm uma cópia isolada, para não ficar trabalho esquecido.</summary>
    public IReadOnlyList<SessionInfo> Recent() =>
        _sessions.Values.Select(s => s.Info)
            .OrderByDescending(s => s.Status is SessionStatus.Running or SessionStatus.Queued).ThenByDescending(s => s.CreatedAt)
            .Where((s, i) => i < options.SessionHistory || s.Status == SessionStatus.Queued || s.Copy is { Removed: false }).ToList();

    private StoredSession Get(string id) =>
        _sessions.GetValueOrDefault(id) ?? throw new CommandException(ErrorCodes.SessionNotFound, id);

    private SessionInfo Update(string id, Func<SessionInfo, SessionInfo> change)
    {
        SessionInfo info;
        lock (_lock)
        {
            var current = Get(id);
            info = WithSlot(change(current.Info));
            if (info == current.Info) return info;
            Save(current with { Info = info });
            // Só depois de guardar: quem ler o número novo já não encontra o estado antigo.
            if (info.Activity == AgentActivity.Working && current.Info.Activity != AgentActivity.Working) _turns.AddOrUpdate(id, 1, (_, n) => n + 1);
        }
        Changed?.Invoke(info);
        return info;
    }

    private void Save(StoredSession session)
    {
        _sessions[session.Info.Id] = session;
        HostFiles.WriteWhole(Path.Combine(DirectoryOf(session.Info.Id), "session.json"), JsonSerializer.Serialize(session));
    }

    /// <summary>Passa para as sessões o estado que os hooks escreveram.</summary>
    public void RefreshActivity()
    {
        foreach (var id in _live.Keys)
        {
            var request = AgentRequests.Open(DirectoryOf(id)).FirstOrDefault(r => !ClosedInConversation(id, r));
            var state = request is null ? ActivityHook.Read(DirectoryOf(id)) : new ActivityState(AgentActivity.NeedsAttention, AgentRequests.Summary(request, Get(id).WorkingDirectory));
            // Mesmo sem novidades: um agente deixa de estar a arrancar ao fim de algum tempo.
            Update(id, s => state is not null && s.Status == SessionStatus.Running ? s with { Activity = state.Activity, ActivityMessage = state.Message, RequestId = request?.Id } : s);
        }
    }

    /// <summary>Lê os tokens das sessões a correr e das que acabaram hoje.</summary>
    public void RefreshUsage()
    {
        var midnight = new DateTimeOffset(DateTime.Today);
        var agents = data.Agents();
        var profiles = new Dictionary<(string Agent, string Profile), ProfileUsage>();
        var projects = new Dictionary<string, ProjectUsage>();
        var byRole = new Dictionary<string, RoleUsage>();
        var conversations = new Dictionary<string, (TokenUsage Total, TokenUsage Since)?>(PathRules.Comparer);
        foreach (var session in _sessions.Values)
        {
            var info = session.Info;
            var open = info.Status == SessionStatus.Running | _lastUsage.TryRemove(info.Id, out _);
            if (session.AgentSessionId is null || !(open || info.EndedAt >= midnight)) continue;
            if (!agents.TryGetValue(info.Agent, out var agent) || agent.Usage != ClaudeUsage.Source || !agent.Profiles.TryGetValue(info.Profile, out var profile)) continue;

            // As sessões retomadas partilham a conversa da original: conta-se uma vez.
            var file = ClaudeUsage.ConversationFile(data.ConfigDir(profile), session.WorkingDirectory, session.AgentSessionId);
            if (!conversations.TryGetValue(file, out var usage))
            {
                conversations[file] = usage = _usage.Read(file, midnight);
                if (usage is { Since: { Responses: > 0 } today })
                {
                    var key = (info.Agent, info.Profile);
                    var sum = profiles.GetValueOrDefault(key) ?? new ProfileUsage(info.Agent, info.Profile, 0, new TokenUsage());
                    profiles[key] = sum with { Conversations = sum.Conversations + 1, Tokens = sum.Tokens.Add(today) };
                    var project = projects.GetValueOrDefault(info.ProjectId) ?? new ProjectUsage(info.ProjectId, 0, new TokenUsage());
                    projects[info.ProjectId] = project with { Conversations = project.Conversations + 1, Tokens = project.Tokens.Add(today) };
                    var role = byRole.GetValueOrDefault(info.Role ?? "") ?? new RoleUsage(info.Role ?? "", 0, new TokenUsage());
                    byRole[role.Role] = role with { Conversations = role.Conversations + 1, Tokens = role.Tokens.Add(today) };
                }
            }
            if (open && usage is { Total: var total }) Update(info.Id, s => s with { Usage = total });
        }
        _usage.ForgetUnused();
        UsageToday = new DailyUsage(DateOnly.FromDateTime(midnight.DateTime), profiles.OrderBy(p => p.Key).Select(p => p.Value).ToList(),
            projects.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).ToList(), byRole.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => r.Value).ToList());
        if (UsageToday.Profiles.Count > 0) history.Save(UsageToday);
    }

    // ---------------------------------------------------------------- lançar

    /// <summary>Um pedido já verificado.</summary>
    /// <param name="CopyLabel">Nome da cópia isolada a criar; null = trabalha no repositório principal.</param>
    private sealed record LaunchPlan(
        StartSessionRequest Request, ProjectDefinition Project, AgentDefinition Agent, AgentProfile Profile,
        string DocsDir, TaskInfo? Task, StoredSession? Source, string? CopyLabel, TaskBranch? Branch = null, Role? Role = null);

    /// <summary>O que se envia ao agente.</summary>
    private sealed record LaunchContent(string Title, SystemPrompt Instructions, bool InstructionsInFile, string FirstMessage);

    private LaunchPlan Check(StartSessionRequest request, string id)
    {
        if (request.Kind == SessionKind.Login) throw new CommandException(ErrorCodes.InvalidRequest);
        var project = data.Project(request.ProjectId);
        if (!Directory.Exists(project.RepoPath)) throw new CommandException(ErrorCodes.ProjectFolderMissing, project.DisplayName);
        var (agent, profile) = Resolve(request.Agent, request.Profile);
        CheckValue(request.Model);
        CheckValue(request.Effort);

        StoredSession? source = null;
        if (request.Kind == SessionKind.Integrate)
        {
            source = WithCopy(request.IntegrateSessionId ?? "");
            if (source.Info.ProjectId != project.Id) throw new CommandException(ErrorCodes.InvalidRequest);
            CheckCopyIsFree(source);
        }

        var docsDir = data.DocsDir(project);
        TaskInfo? task = null;
        if (request.Kind == SessionKind.Review && (request.Isolated || board.Card(project.Id, request.TaskFile) is not { Started: true })) throw new CommandException(ErrorCodes.TaskNotStarted);
        if (request.Kind is SessionKind.Task or SessionKind.Detail or SessionKind.Review)
        {
            task = TaskFiles.Read(Path.Combine(project.RepoPath, docsDir), request.TaskFile).Task;
            if (request.Kind == SessionKind.Task && task.Status == TaskFiles.NotReadyStatus) throw new CommandException(ErrorCodes.TaskNotReady, task.Title);
        }

        // Integrar e organizar são sempre no repositório principal: organizar mexe em ficheiros que não estão no git, como .claude.
        var label = !request.Isolated || request.Kind is SessionKind.Integrate or SessionKind.Organize ? null
            : request.Kind switch { SessionKind.Task => request.TaskFile!, SessionKind.Detail => $"detail-{request.TaskFile}", _ => $"free-{id[9..]}" };
        return new LaunchPlan(request, project, agent, profile, docsDir, task, source, label);
    }

    /// <summary>Junta o papel e, do que não se escolheu, o modelo e o effort dele, se a conta os tiver.</summary>
    private async Task<LaunchPlan> WithRole(LaunchPlan plan)
    {
        var request = plan.Request;
        var id = request.Role ?? Roles.DefaultFor(request.Kind);
        if (string.IsNullOrEmpty(id)) return plan with { Request = request with { Role = "" } };
        // Fora da sessão do gestor, o papel dele falava de ferramentas que não existem.
        if (id == Roles.Manager && request.Kind != SessionKind.Manager) throw new CommandException(ErrorCodes.InvalidRequest);
        var role = roles.Get(id);
        var (model, effort) = (NullIfEmpty(request.Model), NullIfEmpty(request.Effort));
        if (model is null && role.Info.Model is not null || effort is null && role.Info.Effort is not null)
        {
            var available = (await models.List(plan.Project.Id, request.Agent, request.Profile)).Models;
            model ??= available.FirstOrDefault(m => m.Value == role.Info.Model)?.Value;
            var efforts = available.FirstOrDefault(m => m.Value == model)?.Efforts is { Count: > 0 } known ? known : plan.Agent.Efforts;
            effort ??= efforts.FirstOrDefault(e => e == role.Info.Effort);
        }
        return plan with { Request = request with { Role = id, Model = model, Effort = effort }, Role = role };
    }

    private async Task<SessionInfo> StartNow(string id, LaunchPlan plan, string account)
    {
        var (request, project) = (plan.Request, plan.Project);
        if (UsesTaskBranch(request)) plan = await EnterBranch(plan);
        if (plan.CopyLabel is null) return await Start(id, plan, null, account);
        else
        {
            var required = plan.Task is null ? null : string.Join('/', new[] { plan.DocsDir, "tasks", request.TaskFile }.Where(p => !string.IsNullOrEmpty(p)));
            var copy = await OneAtATime(() => IsolatedCopies.Create(project.RepoPath, data.CopiesDir(project), plan.CopyLabel, required));
            try
            {
                return await Start(id, plan, copy, account);
            }
            catch
            {
                // O agente não chegou a arrancar: a cópia está vazia.
                await RemoveUnusedCopy(copy);
                throw;
            }
        }
    }

    /// <param name="request">O que se pediu, sem os valores do papel: se ele mudar, a próxima vez já usa os novos.</param>
    private void RememberChoice(LaunchPlan plan, StartSessionRequest request)
    {
        try
        {
            choices.Set(plan.Project.Id, request.Kind == SessionKind.Review ? TaskChoices.Review : plan.Task!.File, new TaskChoice(request.Agent, request.Profile, NullIfEmpty(request.Model), NullIfEmpty(request.Effort), request.Categories, request.Role));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // O agente já está a correr.
            log.LogWarning("The choice for the task was not saved: {Message}", e.Message);
        }
    }

    /// <summary>Mostra o que o Start ia lançar, sem criar nada.</summary>
    public async Task<LaunchPreview> Preview(StartSessionRequest request)
    {
        if (request.Kind == SessionKind.Manager) throw new CommandException(ErrorCodes.InvalidRequest);
        var id = NewId();
        var plan = await WithRole(Check(request, id));
        if (UsesTaskBranch(request)) plan = plan with { Branch = await PlanBranch(plan) };
        var project = plan.Project;
        var copy = plan.CopyLabel is null ? null : await IsolatedCopies.Preview(project.RepoPath, data.CopiesDir(project), plan.CopyLabel);
        var directory = DirectoryOf(id);
        // A cópia nasce do repositório principal: é lá que se vê que documentos vai ter.
        var content = Compose(plan, project.RepoPath, copy, directory);
        var settings = plan.Agent.ActivityHooks ? Path.Combine(directory, AgentSettingsFile) : ProjectFile(project.Id, "settings.json");
        const string shownBelow = "…";
        var arguments = Arguments(plan, content with { FirstMessage = shownBelow, Instructions = content.Instructions with { Text = shownBelow } },
            plan.Agent.PresetsSessionId ? shownBelow : null, directory, settings, ProjectFile(project.Id, "mcp.json"));

        // Os caminhos completos não saem do PC. Primeiro os mais longos: uns podem estar dentro dos outros.
        var folders = new[]
        {
            (Path: directory, Name: "<session>"), (Path: data.Root, Name: "<Orchestrator>"), (Path: project.RepoPath, Name: "<project>"),
            (Path: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Name: "~"),
        }.Where(f => f.Path.Length > 0).OrderByDescending(f => f.Path.Length).ToList();
        string Short(string text) => folders.Aggregate(text, (t, f) => t.Replace(Path.TrimEndingDirectorySeparator(f.Path), f.Name, PathRules.Comparison));
        return new LaunchPreview(Short($"{plan.Agent.Command} {CommandLine.Join(arguments)}"), Short(content.FirstMessage), Short(content.Instructions.Text), content.Instructions.Parts, copy, plan.Branch, plan.Role?.Info.Id);
    }

    private async Task RemoveUnusedCopy(CopyLocation copy)
    {
        try
        {
            await IsolatedCopies.Remove(copy, false);
        }
        catch (Exception e) when (e is GitException or CommandException)
        {
            log.LogWarning("The unused copy on {Branch} was not removed: {Message}", copy.Branch, e.Message);
        }
    }

    private static string Title(LaunchPlan plan) =>
        plan.Task is { } task ? $"{plan.Project.DisplayName} · {$"{task.Id} {task.Title}".Trim()}"
        : plan.Source?.Copy is { } copy ? $"{plan.Project.DisplayName} · {copy.Branch} → {copy.BaseBranch}"
        : plan.Project.DisplayName;

    private static SessionInfo NewInfo(string id, LaunchPlan plan, string account) => new()
    {
        Id = id,
        ProjectId = plan.Project.Id,
        ProjectName = plan.Project.DisplayName,
        Title = Title(plan),
        Kind = plan.Request.Kind,
        TaskFile = plan.Request.TaskFile,
        Agent = plan.Request.Agent,
        Profile = plan.Request.Profile,
        Model = NullIfEmpty(plan.Request.Model),
        Effort = NullIfEmpty(plan.Request.Effort),
        Role = plan.Role?.Info.Id,
        CreatedAt = DateTimeOffset.UtcNow,
        Account = account,
    };

    /// <param name="folder">Onde o agente vai trabalhar.</param>
    private LaunchContent Compose(LaunchPlan plan, string folder, IsolatedCopy? copy, string directory)
    {
        var (request, project, task, source) = (plan.Request, plan.Project, plan.Task, plan.Source);
        var instructions = prompts.BuildSystemPrompt(project, request.Kind, plan.DocsDir, copy, request.Categories, plan.Branch, plan.Role);
        var inFile = plan.Agent.SystemPrompt != "flag" || instructions.Text.Length > MaxPromptArgument;
        // Numa cópia nova não há mais ninguém.
        var sharedWith = copy is not null ? [] : _sessions.Values.Where(s => IsWorkingIn(s, folder)).Select(s => s.Info.Title).ToList();
        var firstMessage = Prompts.BuildFirstMessage(new FirstMessageInput(
            request.Kind, plan.DocsDir, File.Exists(Path.Combine(folder, plan.DocsDir, "CONTEXT.md")), request.TaskFile, task?.Title,
            inFile && instructions.Text.Length > 0 ? Path.Combine(directory, InstructionsFile) : null, sharedWith, copy, source?.Info.Copy, plan.Branch));
        return new LaunchContent(Title(plan), instructions, inFile, firstMessage);
    }

    private List<string> Arguments(LaunchPlan plan, LaunchContent content, string? agentSessionId, string directory, string? settings, string? mcpConfig) =>
        CommandLine.Fill(plan.Agent.Args.Launch, new Dictionary<string, string?>
        {
            ["sessionId"] = agentSessionId,
            ["name"] = content.Title,
            ["model"] = plan.Request.Model,
            ["effort"] = plan.Request.Effort,
            ["systemPrompt"] = content.InstructionsInFile ? null : content.Instructions.Text,
            ["firstMessage"] = content.FirstMessage,
            ["instructionsDir"] = content.InstructionsInFile ? directory : null,
            ["extraDir"] = ExtraFolder(plan.Request.Kind, plan.Project.Id),
            ["mcpConfig"] = mcpConfig,
            ["settings"] = settings,
        });

    private async Task<SessionInfo> Start(string id, LaunchPlan plan, CopyLocation? copy, string account)
    {
        var (project, agent) = (plan.Project, plan.Agent);
        var folder = copy?.Folder ?? project.RepoPath;
        var isolated = copy is null ? null : new IsolatedCopy(copy.Branch, copy.BaseBranch);
        var directory = Directory.CreateDirectory(DirectoryOf(id)).FullName;
        var content = Compose(plan, folder, isolated, directory);
        File.WriteAllText(Path.Combine(directory, InstructionsFile), content.Instructions.Text);
        var agentSessionId = agent.PresetsSessionId ? Guid.NewGuid().ToString() : null;
        var kind = plan.Request.Kind;
        var readOnly = kind == SessionKind.Manager || plan.Role is { Info.CanEdit: false };
        var arguments = ForKind(kind, Arguments(plan, content, agentSessionId, directory, WriteAgentSettings(agent, project.Id, directory, readOnly, kind), WriteMcpConfig(project.Id, directory, kind)));

        var info = NewInfo(id, plan, account) with
        {
            Status = SessionStatus.Running,
            CanResume = agentSessionId is not null,
            Copy = isolated,
            Branch = plan.Branch?.Name,
            HasChat = agentSessionId is not null && agent.Usage == ClaudeUsage.Source,
        };
        return await Launch(new StoredSession(info, folder, agentSessionId, copy, ReadOnly: readOnly), agent, plan.Profile, arguments);
    }

    /// <summary>Abre o login de um perfil num terminal, para o utilizador o fazer a partir da interface.</summary>
    public Task<SessionInfo> StartLogin(string agentId, string profileId)
    {
        var (agent, profile) = Resolve(agentId, profileId);
        if (data.ConfigDir(profile) is { } configDir) Directory.CreateDirectory(configDir);
        accounts.Forget(agentId, profileId);
        var id = NewId();
        Directory.CreateDirectory(DirectoryOf(id));
        var info = new SessionInfo
        {
            Id = id,
            ProjectId = "",
            ProjectName = "",
            Title = $"Login · {agent.Label} / {profile.Label}",
            Kind = SessionKind.Login,
            Agent = agentId,
            Profile = profileId,
            Status = SessionStatus.Running,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        return Launch(new StoredSession(info, data.Root, null), agent, profile, CommandLine.Fill(agent.Args.Login, new Dictionary<string, string?>()));
    }

    private static string NewId() => $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";

    public async Task<SessionInfo> Resume(string id)
    {
        var previous = Get(id);
        if (previous.Info.Status == SessionStatus.Running) throw new CommandException(ErrorCodes.SessionRunning, previous.Info.Title);
        if (previous.AgentSessionId is null || !Directory.Exists(previous.WorkingDirectory)) throw new CommandException(ErrorCodes.CannotResume, previous.Info.Title);
        // Duas sessões na mesma conversa do agente estragavam o histórico uma da outra.
        if (_sessions.Values.Any(s => s.Info.Status == SessionStatus.Running && s.AgentSessionId == previous.AgentSessionId))
            throw new CommandException(ErrorCodes.SessionRunning, previous.Info.Title);

        if (previous.Info.Kind == SessionKind.Manager && LastManager(previous.Info.ProjectId) is { Info.Status: SessionStatus.Running } manager)
            throw new CommandException(ErrorCodes.SessionRunning, manager.Info.Title);

        // Noutro branch, o agente continuava o trabalho por cima do de outra task.
        if (previous.Info.Branch is { } branch && await Git.Branch(previous.WorkingDirectory) != branch) throw new CommandException(ErrorCodes.TaskBranchNotCurrent, branch);

        var (agent, profile) = Resolve(previous.Info.Agent, previous.Info.Profile);
        var newId = NewId();
        var directory = Directory.CreateDirectory(DirectoryOf(newId)).FullName;
        var kind = previous.Info.Kind;
        var arguments = ForKind(kind, CommandLine.Fill(agent.Args.Resume, new Dictionary<string, string?>
        {
            ["sessionId"] = previous.AgentSessionId,
            ["model"] = previous.Info.Model,
            ["effort"] = previous.Info.Effort,
            ["extraDir"] = ExtraFolder(previous.Info.Kind, previous.Info.ProjectId),
            ["mcpConfig"] = WriteMcpConfig(previous.Info.ProjectId, directory, kind),
            ["settings"] = WriteAgentSettings(agent, previous.Info.ProjectId, directory, previous.ReadOnly, kind),
        }));
        var info = previous.Info with
        {
            Id = newId,
            Status = SessionStatus.Running,
            Activity = AgentActivity.Unknown,
            ActivityMessage = null,
            CreatedAt = DateTimeOffset.UtcNow,
            EndedAt = null,
            ExitCode = null,
            Error = null,
            HasChat = agent.Usage == ClaudeUsage.Source,
            RequestId = null,
        };
        return await Launch(previous with { Info = info }, agent, profile, arguments);
    }

    private HostConnection Connect(string id) => _live[id] = new HostConnection(DirectoryOf(id), (seq, text) => Output?.Invoke(id, seq, text));

    private async Task<SessionInfo> Launch(StoredSession session, AgentDefinition agent, AgentProfile profile, IReadOnlyList<string> arguments)
    {
        var id = session.Info.Id;
        session = session with { Info = WithSlot(session.Info) };
        var directory = DirectoryOf(id);
        HostConnection? host = null;
        var launched = _launching[id] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var (line, list) = CommandLine.Build(agent.Command, arguments);
            HostFiles.WriteLaunch(directory, new HostLaunch(line, session.WorkingDirectory, Columns, Rows, list));
            // Grava antes de lançar: se o runner morrer a meio, o próximo encontra o host.
            lock (_lock) Save(session);
            program.Start(directory, data.BuildEnvironment(agent, profile));
            host = Connect(id);
            await host.Start();
        }
        catch
        {
            _live.TryRemove(id, out _);
            _sessions.TryRemove(id, out _);
            host?.Dispose();
            DeleteDirectory(directory);
            throw;
        }
        finally
        {
            _launching.TryRemove(id, out _);
            launched.SetResult();
        }
        Changed?.Invoke(session.Info);
        _ = Watch(id, host);
        return session.Info;
    }

    private void DeleteDirectory(string directory)
    {
        try
        {
            Directory.Delete(directory, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // O host pode ainda estar a fechar.
            log.LogWarning("Session folder {Folder} was not removed", Path.GetFileName(directory));
        }
    }

    private async Task Watch(string id, HostConnection host)
    {
        try
        {
            Finish(id, await host.Ended);
        }
        catch (OperationCanceledException)
        {
            // O runner está a parar; o agente continua.
            return;
        }
        catch (Exception e)
        {
            log.LogError(e, "Session {Id} failed", id);
            Finish(id, new HostExit(null, DateTimeOffset.UtcNow, e.GetType().Name));
        }
        _live.TryRemove(id, out _);
        host.Dispose();
    }

    /// <summary>Regista o fim de uma sessão. Null: o host acabou à força ou o PC desligou-se.</summary>
    private void Finish(string id, HostExit? exit)
    {
        // Antes de avisar a interface, que vai logo perguntar pela conta.
        if (Get(id).Info is { Kind: SessionKind.Login } login) accounts.Forget(login.Agent, login.Profile);
        if (exit?.Detail is { } detail) log.LogError("Session {Id} failed: {Detail}", id, detail);
        Update(id, s => s with
        {
            Status = exit is null ? SessionStatus.Interrupted : exit.Error is null ? SessionStatus.Ended : SessionStatus.Failed,
            Activity = AgentActivity.Unknown,
            ActivityMessage = null,
            RequestId = null,
            ExitCode = exit?.ExitCode,
            Error = exit?.Error,
            EndedAt = exit?.EndedAt ?? DateTimeOffset.UtcNow,
        });
        _lastUsage[id] = true;
        AgentRequests.CloseAll(DirectoryOf(id));
    }

    private (AgentDefinition, AgentProfile) Resolve(string agentId, string profileId)
    {
        var agent = data.Agent(agentId);
        var profile = agent.Profiles.GetValueOrDefault(profileId) ?? throw new CommandException(ErrorCodes.AgentNotFound, $"{agentId} / {profileId}");
        if (!CommandLine.IsInstalled(agent.Command)) throw new CommandException(ErrorCodes.AgentNotInstalled, agent.Label);
        return (agent, profile);
    }

    /// <summary>Estes valores vêm da interface e entram na linha de comandos: nada que pareça outra opção.</summary>
    private static void CheckValue(string? value)
    {
        if (value is null) return;
        if (value.Length > MaxValueLength || value.StartsWith('-') || value.Any(c => char.IsControl(c) || c == '"'))
            throw new CommandException(ErrorCodes.InvalidRequest);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>Organizar escreve regras na pasta do projecto no Orchestrator, fora do repositório.</summary>
    private string? ExtraFolder(SessionKind kind, string projectId) => kind == SessionKind.Organize ? data.ProjectDir(projectId) : null;

    private string? ProjectFile(string projectId, string name)
    {
        var file = Path.Combine(data.ProjectDir(projectId), name);
        return File.Exists(file) ? file : null;
    }

    /// <summary>As ferramentas do gestor vão à frente: no fim, a opção engolia a primeira mensagem.</summary>
    private static List<string> ForKind(SessionKind kind, List<string> arguments) =>
        kind == SessionKind.Manager ? ["--tools", string.Join(',', ManagerServer.BuiltInTools), .. arguments] : arguments;

    private string? WriteMcpConfig(string projectId, string directory, SessionKind kind)
    {
        var projectFile = ProjectFile(projectId, "mcp.json");
        if (kind != SessionKind.Manager) return projectFile;
        var file = Path.Combine(directory, "mcp.json");
        File.WriteAllText(file, ManagerServer.BuildConfig(projectFile is null ? null : File.ReadAllText(projectFile), program.Executable, directory));
        return file;
    }

    private string? WriteAgentSettings(AgentDefinition agent, string projectId, string directory, bool readOnly, SessionKind kind)
    {
        var projectFile = ProjectFile(projectId, "settings.json");
        if (!agent.ActivityHooks) return projectFile;
        var file = Path.Combine(directory, AgentSettingsFile);
        File.WriteAllText(file, ActivityHook.BuildSettings(projectFile is null ? null : File.ReadAllText(projectFile), program.Executable, directory, readOnly, kind == SessionKind.Manager));
        return file;
    }

    // ---------------------------------------------------------------- cópias isoladas

    private static bool SameFolder(string a, string b) => string.Equals(a, b, PathRules.Comparison);

    private static bool IsWorkingIn(StoredSession session, string folder) =>
        session.Info.Status == SessionStatus.Running && WorksOnFiles(session.Info.Kind) && SameFolder(session.WorkingDirectory, folder);

    private async Task<T> OneAtATime<T>(Func<Task<T>> action)
    {
        await _copies.WaitAsync();
        try
        {
            return await action();
        }
        finally
        {
            _copies.Release();
        }
    }

    private StoredSession WithCopy(string id)
    {
        var session = Get(id);
        return session is { Copy: not null, Info.Copy.Removed: false } ? session : throw new CommandException(ErrorCodes.CopyNotFound);
    }

    /// <summary>Onde está a cópia isolada de uma sessão deste projecto.</summary>
    public CopyLocation CopyOf(string projectId, string id)
    {
        var session = WithCopy(id);
        return session.Info.ProjectId == projectId ? session.Copy! : throw new CommandException(ErrorCodes.CopyNotFound);
    }

    /// <summary>Todas as sessões da mesma cópia: ao retomar, a sessão nova continua na cópia da anterior.</summary>
    private IEnumerable<StoredSession> SessionsOf(CopyLocation copy) => _sessions.Values.Where(s => s.Copy is not null && SameFolder(s.Copy.Path, copy.Path));

    private void CheckCopyIsFree(StoredSession session)
    {
        if (SessionsOf(session.Copy!).FirstOrDefault(s => s.Info.Status == SessionStatus.Running) is { } running)
            throw new CommandException(ErrorCodes.CopyBusy, running.Info.Title);
    }

    private void UpdateCopy(CopyLocation copy, Func<SessionInfo, SessionInfo> change)
    {
        foreach (var session in SessionsOf(copy).ToList()) Update(session.Info.Id, change);
    }

    public Task<CopyDetail> GetCopy(string id)
    {
        var copy = WithCopy(id).Copy!;
        var busy = _sessions.Values.FirstOrDefault(s => IsWorkingIn(s, copy.RepoPath));
        return IsolatedCopies.Detail(copy, busy?.Info.Title);
    }

    public Task<SessionInfo> MergeCopy(string id) => OneAtATime(async () =>
    {
        var session = WithCopy(id);
        CheckCopyIsFree(session);
        await IsolatedCopies.Merge(session.Copy!);
        var now = DateTimeOffset.UtcNow;
        UpdateCopy(session.Copy!, s => s with { Copy = s.Copy! with { MergedAt = now } });
        return Get(id).Info;
    });

    public Task<SessionInfo> RemoveCopy(string id, bool force) => OneAtATime(async () =>
    {
        var session = WithCopy(id);
        CheckCopyIsFree(session);
        await IsolatedCopies.Remove(session.Copy!, force);
        UpdateCopy(session.Copy!, s => s with { Copy = s.Copy! with { Removed = true }, CanResume = false });
        return Get(id).Info;
    });

    // ---------------------------------------------------------------- conversa

    /// <summary>O tamanho que a conversa tinha da última vez que se procurou nela a resposta a um pedido.</summary>
    private readonly ConcurrentDictionary<string, long> _searched = new();

    private bool ClosedInConversation(string id, StoredRequest request)
    {
        if (request.FromSubagent || ConversationFile(Get(id)) is not { } file || !File.Exists(file)) return false;
        var length = new FileInfo(file).Length;
        if (_searched.TryGetValue(request.Id, out var searched) && searched == length) return false;
        _searched[request.Id] = length;
        if (!ClaudeChat.HasResult(file, request.Tool, request.ToolInput, request.At)) return false;
        AgentRequests.Close(DirectoryOf(id), request);
        _searched.TryRemove(request.Id, out _);
        return true;
    }

    /// <summary>Null se a conversa desta sessão não se pode ler.</summary>
    private string? ConversationFile(StoredSession session) =>
        session.Info.HasChat && session.AgentSessionId is not null && data.Agent(session.Info.Agent).Profiles.GetValueOrDefault(session.Info.Profile) is { } profile
            ? ClaudeUsage.ConversationFile(data.ConfigDir(profile), session.WorkingDirectory, session.AgentSessionId) : null;

    public ChatPage Chat(string id, long? before, long? after)
    {
        var session = Get(id);
        var file = ConversationFile(session) ?? throw new CommandException(ErrorCodes.ChatNotAvailable);
        if (before < 0 || after < 0) throw new CommandException(ErrorCodes.InvalidRequest);
        if (after is null) return ClaudeChat.Last(file, session.WorkingDirectory, before);
        return ClaudeChat.After(file, session.WorkingDirectory, after.Value) ?? ClaudeChat.Last(file, session.WorkingDirectory) with { Restarted = true };
    }

    private StoredRequest OpenRequest(string id, string requestId)
    {
        Get(id);
        // Compara com os que existem em vez de ir procurar o ficheiro: o ID vem da interface.
        return AgentRequests.Open(DirectoryOf(id)).FirstOrDefault(r => r.Id == requestId) ?? throw new CommandException(ErrorCodes.RequestClosed);
    }

    public AgentRequest AgentRequest(string id, string requestId) => AgentRequests.Describe(OpenRequest(id, requestId), Get(id).WorkingDirectory);

    /// <summary>Responde a um pedido do agente e devolve o nome da ferramenta.</summary>
    public async Task<string> Answer(string id, string requestId, RequestAnswer answer)
    {
        var request = OpenRequest(id, requestId);
        if (answer.Message is { Length: > MaxMessageLength }) throw new CommandException(ErrorCodes.InvalidRequest);
        var directory = DirectoryOf(id);
        var decision = AgentRequests.Decide(request, answer);
        var refused = answer.Choice == RequestChoice.Refuse;
        // Antes de entregar: o que o agente fizer a seguir tem de ficar por cima disto.
        ActivityHook.Save(directory, new ActivityState(refused ? AgentActivity.Waiting : AgentActivity.Working, null));
        if (!await AgentRequests.Deliver(directory, requestId, decision)) throw new CommandException(ErrorCodes.RequestClosed);
        if (refused && !string.IsNullOrWhiteSpace(answer.Message))
        {
            // O agente ainda está a parar: antes disso a mensagem perdia-se.
            await Task.Delay(options.InterruptMilliseconds);
            await SendMessage(id, answer.Message.Trim());
        }
        RefreshActivity();
        return request.Tool;
    }

    private async Task SendMessage(string id, string text)
    {
        // Colagem delimitada: as quebras de linha ficam na mensagem em vez de a enviarem a meio. O Enter vai à parte.
        text = text.Replace("\x1b", "");
        Write(id, text.Contains('\n') ? $"\x1b[200~{text}\x1b[201~" : text);
        await Task.Delay(SubmitMilliseconds);
        Write(id, "\r");
    }

    // ---------------------------------------------------------------- terminal

    public async Task<SessionInfo> Stop(string id)
    {
        var session = Get(id);
        if (session.Info.Status == SessionStatus.Queued) return await Cancel(id);
        if (_launching.TryGetValue(id, out var launching))
        {
            await launching.Task;
            session = Get(id);
        }
        if (_live.TryGetValue(id, out var live)) _ = live.Kill();
        return session.Info;
    }

    public async Task<TerminalSnapshot> Attach(string id)
    {
        Get(id);
        return (_live.TryGetValue(id, out var live) ? await live.Attach() : null) ?? new TerminalSnapshot(ReadLogTail(id), 0, false);
    }

    public void Detach(string id)
    {
        if (_live.TryGetValue(id, out var live)) live.Detach();
    }

    public void Write(string id, string text)
    {
        if (!_live.TryGetValue(id, out var live)) return;
        live.Write(text);
        // O utilizador respondeu ao que o agente pedia: volta a "a trabalhar" até o próximo hook dizer o contrário.
        if (text.Contains('\r') && _sessions.TryGetValue(id, out var s) && s.Info.Activity == AgentActivity.NeedsAttention)
        {
            // Não fecha um pedido aberto: um Enter pode ser só um passo de um menu.
            ActivityHook.Save(DirectoryOf(id), new ActivityState(AgentActivity.Working, null));
            RefreshActivity();
        }
    }

    public void Resize(string id, int columns, int rows)
    {
        if (columns is < MinColumns or > MaxColumns || rows is < MinRows or > MaxRows) return;
        if (_live.TryGetValue(id, out var live)) live.Resize(columns, rows);
    }

    private string ReadLogTail(string id)
    {
        var file = Path.Combine(DirectoryOf(id), LiveTerminal.LogFile);
        if (!File.Exists(file)) return "";
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Seek(-Math.Min(stream.Length, LiveTerminal.BufferLength), SeekOrigin.End);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Larga os hosts sem os parar: o próximo runner volta a ligar-se a eles.</summary>
    public void Dispose()
    {
        foreach (var live in _live.Values) live.Dispose();
    }
}
