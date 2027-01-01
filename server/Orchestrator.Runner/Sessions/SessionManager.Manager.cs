using System.Collections.Concurrent;
using Orchestrator.Contracts;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner.Sessions;

/// <summary>
/// O gestor de cada projecto: uma sessão que não ocupa lugar nem a pasta, e que só age pelas ferramentas do ManagerServer.
/// Nada arranca sem um plano aprovado pelo utilizador, e integrar é sempre com ele.
/// </summary>
public sealed partial class SessionManager
{
    /// <summary>Distingue os avisos do que o utilizador escreve.</summary>
    private const string NoticePrefix = "[Orchestrator] ";
    /// <summary>O gestor demora um momento a dizer que está a trabalhar: antes disso não se envia mais nada.</summary>
    private static readonly TimeSpan NoticePause = TimeSpan.FromSeconds(5);
    /// <summary>Um texto a meio no terminal, se ninguém o acabar, não pode calar os avisos para sempre.</summary>
    private static readonly TimeSpan TypingTime = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _opening = new(1, 1);
    private readonly ConcurrentDictionary<string, DateTime> _typing = new();
    private readonly ConcurrentDictionary<string, DateTime> _notified = new();
    /// <summary>Gestores interrompidos que já se tentou retomar: se falhar, só o utilizador volta a tentar.</summary>
    private readonly ConcurrentDictionary<string, bool> _revived = new();

    /// <summary>Um login e o gestor não mexem em ficheiros.</summary>
    private static bool WorksOnFiles(SessionKind kind) => kind is not (SessionKind.Login or SessionKind.Manager);

    private StoredSession? LastManager(string projectId) =>
        _sessions.Values.Where(s => s.Info.Kind == SessionKind.Manager && s.Info.ProjectId == projectId)
            .OrderByDescending(s => s.Info.Status == SessionStatus.Running).ThenByDescending(s => s.Info.CreatedAt).FirstOrDefault();

    /// <summary>Precisa de um agente que diga quando está à espera, para lhe poder dar os avisos.</summary>
    private static bool CanManage(AgentDefinition agent) => agent is { ActivityHooks: true, PresetsSessionId: true, Usage: ClaudeUsage.Source };

    public async Task<SessionInfo> OpenManager(string projectId, bool fresh = false)
    {
        await _opening.WaitAsync();
        try
        {
            var project = data.Project(projectId);
            var last = LastManager(project.Id);
            if (last?.Info.Status == SessionStatus.Running) return last.Info;
            // Sem conversa gravada (por exemplo, se nunca se lhe disse nada) não há o que retomar.
            if (!fresh && last is not null && ConversationFile(last) is { } file && File.Exists(file)) return await Resume(last.Info.Id);

            var agents = data.Agents().Where(a => CanManage(a.Value) && CommandLineInstalled(a.Value)).ToList();
            if (agents.Count == 0) throw new CommandException(ErrorCodes.ManagerNotSupported);
            var (agentId, agent) = agents.FirstOrDefault(a => a.Key == project.DefaultAgent) is { Value: not null } preferred ? preferred : agents[0];
            var profile = agentId == project.DefaultAgent && project.DefaultProfile is { } own && agent.Profiles.ContainsKey(own) ? own
                : agent.DefaultProfile is { } usual && agent.Profiles.ContainsKey(usual) ? usual : agent.Profiles.Keys.First();
            var id = NewId();
            var plan = await WithRole(Check(new StartSessionRequest(project.Id, SessionKind.Manager, agentId, profile), id));
            return await Start(id, plan, null, await accounts.Key(agentId, profile));
        }
        finally
        {
            _opening.Release();
        }
    }

    private static bool CommandLineInstalled(AgentDefinition agent) => Terminal.CommandLine.IsInstalled(agent.Command);

    // ---------------------------------------------------------------- decisões do utilizador

    public PlanDetail GetPlan(string projectId)
    {
        var plan = plans.Get(data.Project(projectId).Id).Plan ?? throw new CommandException(ErrorCodes.PlanChanged);
        return new PlanDetail(plan.Info, plan.Steps.Where(s => s.Task is not null).ToDictionary(s => s.Info.Number, s => s.Task!.Text));
    }

    public async Task<ManagerPlan> ApprovePlan(string projectId, string planId)
    {
        var plan = Decide(projectId, planId, PlanStatus.Approved, [PlanStatus.Proposed], "The user approved the plan. Start the first step.");
        try
        {
            // Com o PC reiniciado ou a sessão parada, ninguém recebia o aviso.
            if (LastManager(projectId)?.Info.Status != SessionStatus.Running) await OpenManager(projectId);
        }
        catch (CommandException e)
        {
            log.LogWarning("The plan was approved but the manager did not open: {Message}", e.Message);
        }
        return plan;
    }

    public ManagerPlan StopPlan(string projectId, string planId) => Decide(projectId, planId, PlanStatus.Stopped, [PlanStatus.Proposed, PlanStatus.Approved], null);

    private ManagerPlan Decide(string projectId, string planId, PlanStatus status, PlanStatus[] from, string? notice)
    {
        var next = plans.Change(data.Project(projectId).Id, p =>
        {
            if (p.Plan is not { } plan || plan.Id != planId || !from.Contains(plan.Status)) throw new CommandException(ErrorCodes.PlanChanged);
            // Os avisos por entregar eram sobre o que já não vale.
            p = p with { Plan = plan with { Status = status, Integrate = null }, Notices = [] };
            return notice is null ? p : p.Tell(notice);
        });
        ShowManager(projectId);
        return next.Plan!.Info;
    }

    // ---------------------------------------------------------------- acompanhar os agentes

    /// <summary>Actualiza o estado de cada passo e avisa o gestor do que mudou. Corre depois do RefreshBoard, de que depende.</summary>
    public async Task RefreshPlans()
    {
        foreach (var projectId in plans.Projects())
        {
            plans.Change(projectId, Observe);
            ShowManager(projectId);
            await DeliverNotices(projectId);

            ProjectPlans Observe(ProjectPlans p)
            {
                if (p.Plan is not { Status: not PlanStatus.Complete } plan) return p;
                var next = p;
                foreach (var step in plan.Steps)
                {
                    var (state, session) = StateOf(projectId, plan, step.Info);
                    if (state == step.Info.State && session == step.Info.SessionId) continue;
                    next = next with { Plan = next.Plan!.With(step with { Info = step.Info with { State = state, SessionId = session } }) };
                    if (plan.Status == PlanStatus.Approved && state != step.Info.State && Describe(step.Info with { SessionId = session }, state) is { } notice) next = next.Tell(notice);
                }
                if (plan.Integrate is { } file && board.Card(projectId, file)?.Column != BoardColumn.Review) next = next with { Plan = next.Plan! with { Integrate = null } };
                if (plan.Status == PlanStatus.Approved && next.Plan!.Steps.All(s => s.Info.State == PlanStepState.Completed || s.Info is { Kind: SessionKind.Review, State: PlanStepState.Done }))
                    next = (next with { Plan = next.Plan with { Status = PlanStatus.Complete } }).Tell("The plan is complete. Tell the user the result in a few lines.");
                return next;
            }
        }
    }

    private static string? Describe(PlanStep step, PlanStepState state)
    {
        var name = $"Step {step.Number} ({(step.Kind == SessionKind.Review ? "review" : "task")} {step.TaskFile})";
        return state switch
        {
            PlanStepState.Done when step.Kind == SessionKind.Review => $"{name} is finished. Read the verdict with agent_summary, agent {step.SessionId}.",
            PlanStepState.Done => $"{name} is finished, with everything committed, and is in review. Agent {step.SessionId}.",
            PlanStepState.Waiting => $"{name}: the agent {step.SessionId} stopped without finishing. It may have a question, or work that is not committed.",
            PlanStepState.Failed => $"{name}: the agent {step.SessionId} ended before finishing, or did not start. The user may have stopped it: ask before starting the step again.",
            PlanStepState.Completed when step.Kind == SessionKind.Task => $"{name}: the task was completed and integrated.",
            PlanStepState.Pending => $"{name} was taken out of the queue. Ask the user before starting it again.",
            _ => null,
        };
    }

    /// <summary>A sessão de um passo; se foi retomada, a que a continua.</summary>
    private SessionInfo? SessionOf(PlanStep step)
    {
        if (step.SessionId is null || !_sessions.TryGetValue(step.SessionId, out var session)) return null;
        return session.AgentSessionId is null ? session.Info
            : _sessions.Values.Where(s => s.AgentSessionId == session.AgentSessionId).MaxBy(s => s.Info.CreatedAt)!.Info;
    }

    private (PlanStepState State, string? SessionId) StateOf(string projectId, StoredPlan plan, PlanStep step)
    {
        if (step.State == PlanStepState.Completed) return (step.State, step.SessionId);
        var card = step.TaskFile is null ? null : board.Card(projectId, step.TaskFile);
        // Também pode ter sido feita à mão, depois de o plano ser proposto.
        if (step.Kind == SessionKind.Task && card is { Column: BoardColumn.Done } && card.MovedAt > plan.At) return (PlanStepState.Completed, step.SessionId);
        // O utilizador concluiu a task sem esperar pela revisão: já não há nada para rever.
        if (step.Kind == SessionKind.Review && step.State != PlanStepState.Done && SessionOf(step)?.Status is not (SessionStatus.Running or SessionStatus.Queued)
            && plan.Steps.First(s => s.Info.Number == step.Number).Of is { } of && plan.Steps.Any(s => s.Info.Number == of && s.Info.State == PlanStepState.Completed)) return (PlanStepState.Completed, step.SessionId);
        if (step.SessionId is null) return (step.State, null);
        // Só desaparece quem saiu da fila sem chegar a correr.
        if (SessionOf(step) is not { } session) return (PlanStepState.Pending, null);
        return (StateOf(), session.Id);

        PlanStepState StateOf()
        {
            if (session.Status == SessionStatus.Queued) return PlanStepState.Queued;
            var running = session.Status == SessionStatus.Running;
            if (session.UsesSlot || running && session.Activity != AgentActivity.Waiting) return PlanStepState.Running;
            if (step.Kind == SessionKind.Review) return running || step.State == PlanStepState.Done ? PlanStepState.Done : PlanStepState.Failed;
            if (card is { Column: BoardColumn.Review }) return PlanStepState.Done;
            if (card is not { Column: BoardColumn.Doing }) return running ? PlanStepState.Waiting : PlanStepState.Failed;
            if (!running && step.State == PlanStepState.Failed) return PlanStepState.Failed;
            // O quadro ainda não verificou se o trabalho está completo.
            if (!_settled.TryGetValue((projectId, step.TaskFile!), out var seen) || seen != (session.Id, _turns.GetValueOrDefault(session.Id), session.Status, session.Activity)) return session.Status == SessionStatus.Failed ? PlanStepState.Failed : PlanStepState.Running;
            return running ? PlanStepState.Waiting : PlanStepState.Failed;
        }
    }

    /// <summary>Mostra na sessão do gestor o que ele espera.</summary>
    private void ShowManager(string projectId)
    {
        if (LastManager(projectId) is not { } manager) return;
        var plan = plans.Get(projectId).Plan;
        ManagerRequest? asks = plan switch
        {
            { Status: PlanStatus.Proposed } => ManagerRequest.Plan,
            { Status: PlanStatus.Approved, Integrate: not null } => ManagerRequest.Integration,
            _ => null,
        };
        var waits = plan?.Status == PlanStatus.Approved && plan.Steps.Any(s => s.Info.State is PlanStepState.Running or PlanStepState.Queued);
        Update(manager.Info.Id, s => s with { Asks = asks, WaitsForAgents = waits });
    }

    /// <summary>Junta os avisos e só os entrega com o gestor parado, para não cair em cima do que o utilizador estiver a escrever.</summary>
    private async Task DeliverNotices(string projectId)
    {
        var waiting = plans.Get(projectId).Notices;
        if (waiting.Count == 0 || LastManager(projectId) is not { } manager) return;
        var id = manager.Info.Id;
        // Parado pelo utilizador fica parado: recebe os avisos quando ele o abrir.
        if (manager.Info.Status == SessionStatus.Interrupted && plans.Get(projectId).Plan?.Status == PlanStatus.Approved && _revived.TryAdd(id, true))
        {
            await OpenManager(projectId);
            return;
        }
        var now = DateTime.UtcNow;
        if (manager.Info is not { Status: SessionStatus.Running, Activity: AgentActivity.Waiting, RequestId: null }) return;
        if (_typing.TryGetValue(id, out var typed) && now - typed < TypingTime || _notified.TryGetValue(id, out var last) && now - last < NoticePause) return;
        _notified[id] = now;
        await SendMessage(id, NoticePrefix + string.Join('\n', waiting));
        plans.Change(projectId, p => p with { Notices = p.Notices.Skip(waiting.Count).ToList() });
    }

    /// <summary>O que o utilizador escreve no terminal ou na conversa.</summary>
    public void WriteFromUser(string id, string text)
    {
        if (text.EndsWith('\r') || text is "\x03" or "\x1b") _typing.TryRemove(id, out _);
        else if (!text.StartsWith('\x1b') || text.StartsWith("\x1b[200~", StringComparison.Ordinal)) _typing[id] = DateTime.UtcNow;
        Write(id, text);
    }
}
