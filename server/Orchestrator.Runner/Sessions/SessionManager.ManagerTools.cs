using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrator.Contracts;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner.Sessions;

/// <summary>O que cada ferramenta do gestor faz. O projecto vem da sessão dele, nunca do que ele pede.</summary>
public sealed partial class SessionManager
{
    private const int MaxPlanSummary = 2000, MaxTaskTitle = 120, MaxTaskText = 20_000, MaxManagerMessage = 10_000, MaxReport = 6000;
    private const int MaxListed = 50, MaxEndedAgents = 10;
    private static readonly string[] TaskTypes = ["feature", "bug", "refactor", "docs"], TaskPriorities = ["alta", "média", "baixa"];
    private static readonly JsonSerializerOptions ToolFormat = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private sealed record ProposedTask(string? Title, string? Type, string? Priority, string? Text);
    private sealed record ProposedStep(string? Kind, string? Task, ProposedTask? NewTask, int? OfStep, string? Role, string? Model, string? Effort, bool? Parallel);
    private sealed record Proposal(string? Summary, IReadOnlyList<ProposedStep>? Steps);
    private sealed record StepCall(int? Step, string? Message);
    private sealed record SummaryCall(string? Agent);

    /// <summary>Atende as chamadas dos gestores que estão a correr.</summary>
    public async Task AnswerManagers()
    {
        foreach (var manager in _sessions.Values.Where(s => s.Info is { Kind: SessionKind.Manager, Status: SessionStatus.Running }).ToList())
        {
            var directory = DirectoryOf(manager.Info.Id);
            foreach (var call in ManagerServer.Take(directory)) ManagerServer.Answer(directory, call.Id, await Execute(manager, call));
        }
    }

    private async Task<ManagerReply> Execute(StoredSession manager, ManagerCall call)
    {
        var projectId = manager.Info.ProjectId;
        T Read<T>() => call.Arguments.Deserialize<T>(ToolFormat)!;
        try
        {
            var text = call.Tool switch
            {
                ManagerToolList.ListWork => await ListWork(manager.Info),
                ManagerToolList.AgentSummary => await Summarise(projectId, Read<SummaryCall>().Agent),
                ManagerToolList.ProposePlan => await Propose(manager.Info, Read<Proposal>()),
                ManagerToolList.StartStep => await StartStep(manager.Info, Read<StepCall>().Step),
                ManagerToolList.MessageAgent => await MessageAgent(projectId, Read<StepCall>()),
                ManagerToolList.StopAgent => await StopAgent(projectId, Read<StepCall>().Step),
                ManagerToolList.RequestIntegration => RequestIntegration(projectId, Read<StepCall>().Step),
                _ => throw new ManagerRefusal("Unknown tool."),
            };
            return new ManagerReply(text, false);
        }
        catch (ManagerRefusal e)
        {
            return new ManagerReply(e.Message, true);
        }
        catch (JsonException)
        {
            return new ManagerReply("The arguments do not have the expected format.", true);
        }
        catch (CommandException e)
        {
            return new ManagerReply($"Refused: {e.Code}{(e.Detail is null ? "" : $" ({e.Detail})")}. If the user has to do something about it, say so.", true);
        }
        catch (Exception e)
        {
            // O detalhe fica no log do PC.
            log.LogError(e, "Manager tool {Tool} failed", call.Tool);
            return new ManagerReply("The Orchestrator could not do this. Tell the user to see the runner log.", true);
        }
    }

    // ---------------------------------------------------------------- ler

    private static string Json(object value) => JsonSerializer.Serialize(value, ToolFormat);

    private static object Show(SessionInfo s) => new
    {
        agent = s.Id, kind = s.Kind.ToString(), task = s.TaskFile, role = s.Role, model = s.Model, status = s.Status.ToString(),
        activity = s.Status == SessionStatus.Running ? s.Activity.ToString() : null, waiting_for = s.Wait?.ToString(),
    };

    private static object? Show(StoredPlan? plan) => plan is null ? null : new
    {
        status = plan.Status.ToString(), integration_requested = plan.Integrate,
        steps = plan.Steps.Select(s => new
        {
            step = s.Info.Number, kind = s.Info.Kind.ToString(), task = s.Info.TaskFile, title = s.Info.Title, role = s.Info.Role, model = s.Info.Model,
            parallel = s.Info.Parallel ? true : (bool?)null, state = s.Info.State.ToString(), agent = s.Info.SessionId,
        }),
    };

    private async Task<string> ListWork(SessionInfo manager)
    {
        var project = data.Project(manager.ProjectId);
        var sessions = _sessions.Values.Select(s => s.Info).Where(s => s.ProjectId == project.Id && WorksOnFiles(s.Kind)).OrderByDescending(s => s.CreatedAt).ToList();
        var open = sessions.Where(s => s.Status is SessionStatus.Running or SessionStatus.Queued).ToList();
        var available = (await models.List(project.Id, manager.Agent, manager.Profile)).Models;
        return Json(new
        {
            project = project.DisplayName,
            branch = await Git.Branch(project.RepoPath),
            tasks = TaskFiles.List(Path.Combine(project.RepoPath, data.DocsDir(project))).Take(MaxListed).Select(t => new { file = t.File, title = t.Title, status = t.Status, priority = t.Priority }),
            board = board.Cards(project.Id).Select(c => new { task = c.File, column = c.Column.ToString(), branch = c.Branch }),
            agents = open.Concat(sessions.Except(open).Take(MaxEndedAgents)).Select(Show),
            limits = new { this_project = limits.Project(project.Id), this_pc = limits.Pc, at_work_in_project = open.Count(s => s.UsesSlot) },
            roles = roles.List().Where(r => r.Id != Roles.Manager).Select(r => new { id = r.Id, name = r.Name, model = r.Model, can_edit = r.CanEdit }),
            models = available.Select(m => m.Value),
            plan = Show(plans.Get(project.Id).Plan),
        });
    }

    private async Task<string> Summarise(string projectId, string? agent)
    {
        if (agent is null || !_sessions.TryGetValue(agent, out var session) || session.Info.ProjectId != projectId || !WorksOnFiles(session.Info.Kind))
            throw new ManagerRefusal("There is no agent with this id in this project. Use list_work to see them.");
        var info = session.Info;
        IReadOnlyList<string> commits = [], files = [];
        var (branch, origin, folder) = info.Copy is { Removed: false } ? (info.Copy.Branch, info.Copy.BaseBranch, session.Copy!.RepoPath)
            : info.Branch is { } own ? (own, board.BaseOf(projectId, own), session.WorkingDirectory) : (null, null, "");
        if (branch is not null && origin is not null)
        {
            var log = await Git.Run(folder, "log", "--format=%h %s", "-n", $"{MaxListed}", $"{origin}..{branch}", "--");
            var changed = await Git.Run(folder, "diff", "--name-status", $"{origin}...{branch}", "--");
            if (log.Ok) commits = log.Lines;
            if (changed.Ok) files = changed.Lines;
        }
        var report = ConversationFile(session) is { } file && File.Exists(file) ? ClaudeChat.Last(file, session.WorkingDirectory).Items.LastOrDefault(i => i.Role == ChatRole.Agent)?.Text : null;
        return Json(new
        {
            agent = Show(info), branch, commits, files = files.Take(MaxListed), more_files = files.Count > MaxListed ? files.Count - MaxListed : (int?)null,
            last_message = report is { Length: > MaxReport } ? report[..MaxReport] + " …" : report,
        });
    }

    // ---------------------------------------------------------------- propor

    private async Task<string> Propose(SessionInfo manager, Proposal proposal)
    {
        var project = data.Project(manager.ProjectId);
        var summary = (proposal.Summary ?? "").Trim();
        if (summary.Length is 0 or > MaxPlanSummary) throw new ManagerRefusal($"The summary is required, with {MaxPlanSummary} characters at most.");
        if (proposal.Steps is not { Count: > 0 } wanted || wanted.Count > options.PlanSteps) throw new ManagerRefusal($"A plan has between 1 and {options.PlanSteps} steps.");
        var tasks = TaskFiles.List(Path.Combine(project.RepoPath, data.DocsDir(project)));
        var available = (await models.List(project.Id, manager.Agent, manager.Profile)).Models;
        var agent = data.Agent(manager.Agent);

        var steps = new List<StoredStep>();
        for (var i = 0; i < wanted.Count; i++) steps.Add(Checked(wanted[i], i + 1));
        plans.Change(project.Id, p =>
        {
            // O que já está a correr continua, e os limites de repetição também: propor outra vez não os renova.
            var before = p.Plan?.Steps.Where(s => s.Info.TaskFile is not null).ToLookup(s => (s.Info.Kind, s.Info.TaskFile));
            var next = steps.Select(s => s.Info.TaskFile is not null && before?[(s.Info.Kind, s.Info.TaskFile)].LastOrDefault() is { Info.State: not PlanStepState.Completed } old
                ? s with { Info = s.Info with { State = old.Info.State, SessionId = old.Info.SessionId }, Starts = old.Starts, Rounds = old.Rounds, Messages = old.Messages } : s).ToList();
            return p with { Plan = new StoredPlan(Guid.NewGuid().ToString("N"), PlanStatus.Proposed, summary, next, DateTimeOffset.UtcNow), Notices = [] };
        });
        ShowManager(project.Id);
        return "The plan is being shown to the user. Do not repeat it in your answer. Stop now: a notice arrives when it is approved, and the user writes to you if something has to change.";

        StoredStep Checked(ProposedStep step, int number)
        {
            ManagerRefusal Wrong(string reason) => new($"Step {number}: {reason}");
            var kind = step.Kind switch { "task" => SessionKind.Task, "review" => SessionKind.Review, _ => throw Wrong("kind must be task or review.") };
            var isTask = kind == SessionKind.Task;
            if (new object?[] { step.Task, step.NewTask, step.OfStep }.Count(x => x is not null) != 1) throw Wrong("use exactly one of task, new_task and of_step.");
            if (isTask ? step.OfStep is not null : step.NewTask is not null) throw Wrong(isTask ? "of_step is only for a review." : "new_task is only for a task.");
            if (step.Parallel == true && (!isTask || number == 1)) throw Wrong("parallel is only for a task that comes after another step.");

            string? file = null;
            string title;
            NewTask? created = null;
            if (step.NewTask is { } proposed)
            {
                title = OneLine(proposed.Title);
                if (title.Length is 0 or > MaxTaskTitle) throw Wrong($"the title is required, with {MaxTaskTitle} characters at most.");
                if (!TaskTypes.Contains(proposed.Type)) throw Wrong($"type must be one of {string.Join(", ", TaskTypes)}.");
                if (proposed.Priority is not null && !TaskPriorities.Contains(proposed.Priority)) throw Wrong($"priority must be one of {string.Join(", ", TaskPriorities)}.");
                var text = (proposed.Text ?? "").ReplaceLineEndings("\n").Trim();
                if (text.Length is 0 or > MaxTaskText || text.Any(c => char.IsControl(c) && c is not ('\n' or '\t'))) throw Wrong($"the text is required, with {MaxTaskText} characters at most.");
                if (text.StartsWith("---", StringComparison.Ordinal)) throw Wrong("write the text without the header: it is added automatically.");
                created = new NewTask(title, proposed.Type!, proposed.Priority ?? TaskPriorities[1], text);
            }
            else if (step.OfStep is { } of)
            {
                if (of < 1 || of >= number || steps[of - 1].Info.Kind != SessionKind.Task) throw Wrong("of_step must be an earlier step of kind task.");
                (file, title) = (steps[of - 1].Info.TaskFile, steps[of - 1].Info.Title);
            }
            else
            {
                var task = tasks.FirstOrDefault(t => t.File == step.Task) ?? throw Wrong($"there is no task {step.Task}. Use list_work to see them.");
                if (isTask && task.Status != TaskFiles.ReadyStatus) throw Wrong($"the task {task.File} is not ready to be carried out (status {task.Status}).");
                if (!isTask && !steps.Any(s => s.Info.TaskFile == task.File) && board.Card(project.Id, task.File) is not { Started: true }) throw Wrong("there is no work to review in this task yet.");
                if (isTask && steps.Any(s => s.Info.Kind == SessionKind.Task && s.Info.TaskFile == task.File)) throw Wrong("this task is already in another step.");
                (file, title) = (task.File, $"{task.Id} {task.Title}".Trim());
            }

            var roleId = NullIfEmpty(step.Role) ?? Roles.DefaultFor(kind)!;
            var role = roles.List().FirstOrDefault(r => r.Id == roleId && r.Id != Roles.Manager) ?? throw Wrong($"there is no role {roleId}.");
            if (isTask && !role.CanEdit) throw Wrong($"the role {roleId} cannot change files, so it cannot carry out a task.");
            // O modelo e o effort ficam já escolhidos: o utilizador aprova o que vai mesmo correr.
            if (NullIfEmpty(step.Model) is { } asked && available.All(m => m.Value != asked)) throw Wrong($"the model {asked} is not available. Available: {string.Join(", ", available.Select(m => m.Value))}.");
            var model = NullIfEmpty(step.Model) ?? available.FirstOrDefault(m => m.Value == role.Model)?.Value;
            var efforts = available.FirstOrDefault(m => m.Value == model)?.Efforts is { Count: > 0 } known ? known : agent.Efforts;
            if (NullIfEmpty(step.Effort) is { } level && !efforts.Contains(level)) throw Wrong($"the effort {level} is not available. Available: {string.Join(", ", efforts)}.");
            var effort = NullIfEmpty(step.Effort) ?? efforts.FirstOrDefault(e => e == role.Effort);
            return new StoredStep(new PlanStep(number, kind, file, title, created is not null, role.Id, model, effort, step.Parallel == true), created, step.OfStep);
        }
    }

    private static string OneLine(string? text) => string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // ---------------------------------------------------------------- agir

    private (StoredPlan Plan, StoredStep Step) ApprovedStep(string projectId, int? number)
    {
        if (plans.Get(projectId).Plan is not { Status: PlanStatus.Approved } plan) throw new ManagerRefusal("There is no plan approved by the user. Propose one, or wait for the approval.");
        return (plan, plan.Steps.FirstOrDefault(s => s.Info.Number == number) ?? throw new ManagerRefusal($"The approved plan has no step {number}."));
    }

    /// <summary>Muda um passo, se o plano ainda for o mesmo.</summary>
    private void ChangeStep(string projectId, string planId, int number, Func<StoredStep, StoredStep> change) => plans.Change(projectId, p =>
        p.Plan is { } plan && plan.Id == planId ? p with { Plan = plan.With(change(plan.Steps[number - 1])) } : p);

    private static bool IsSettled(StoredStep step) => step.Info.State is PlanStepState.Done or PlanStepState.Completed;

    private async Task<string> StartStep(SessionInfo manager, int? number)
    {
        var projectId = manager.ProjectId;
        var (plan, step) = ApprovedStep(projectId, number);
        var info = step.Info;
        if (info.State is PlanStepState.Queued or PlanStepState.Running or PlanStepState.Completed) throw new ManagerRefusal($"Step {number} is already in the state {info.State}.");
        if (SessionOf(info) is { Status: SessionStatus.Running }) throw new ManagerRefusal($"The agent of step {number} is still open. Use message_agent.");
        if (step.Starts > options.PlanRounds) throw new ManagerRefusal($"Step {number} was already started {step.Starts} times. Ask the user what to do.");
        // Um passo em paralelo só espera pelo que vem antes do grupo dele.
        var group = info.Number - 1;
        while (group > 0 && plan.Steps[group].Info.Parallel) group--;
        if (plan.Steps.Take(group).FirstOrDefault(s => !IsSettled(s)) is { } missing) throw new ManagerRefusal($"Step {missing.Info.Number} is not finished yet.");

        var file = info.TaskFile ?? (info.Kind == SessionKind.Task ? CreateTask(projectId, plan.Id, step) : TaskOfReview(plan, step));
        // Ninguém pode pôr dois agentes a fazer a mesma coisa, mesmo que o outro não seja do plano.
        if (SessionsOfTask(projectId, file).FirstOrDefault(s => s.Kind == info.Kind && s.Status is SessionStatus.Running or SessionStatus.Queued) is { } other) throw new ManagerRefusal($"The agent {other.Id} is already open for this task.");
        var session = await Start(new StartSessionRequest(projectId, info.Kind, manager.Agent, manager.Profile, file, info.Model, info.Effort, Parallel: info.Parallel, Role: info.Role), false);
        ChangeStep(projectId, plan.Id, info.Number, s => s with
        {
            Info = s.Info with { TaskFile = file, SessionId = session.Id, State = session.Status == SessionStatus.Queued ? PlanStepState.Queued : PlanStepState.Running }, Starts = s.Starts + 1,
        });
        ShowManager(projectId);
        return session.Status == SessionStatus.Queued
            ? $"Step {number} is in the queue (waiting for: {session.Wait}). It starts by itself. Stop now: a notice arrives when there is news."
            : $"Step {number} started, agent {session.Id}. Stop now: a notice arrives when it finishes.";
    }

    private static string TaskOfReview(StoredPlan plan, StoredStep step) =>
        plan.Steps.FirstOrDefault(s => s.Info.Number == step.Of)?.Info.TaskFile
            ?? throw new ManagerRefusal("The task of this review has not started yet.");

    /// <summary>
    /// Escreve o ficheiro com o texto aprovado. Só agora, e não na aprovação: por commitar, atrapalhava os passos anteriores.
    /// </summary>
    private string CreateTask(string projectId, string planId, StoredStep step)
    {
        var project = data.Project(projectId);
        var task = step.Task!;
        var folder = Path.Combine(project.RepoPath, data.DocsDir(project), "tasks");
        Directory.CreateDirectory(folder);
        var used = TaskFiles.List(Path.GetDirectoryName(folder)!).Select(t => t.Id).Concat(board.Cards(projectId).Select(c => c.Id))
            .Select(id => int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).DefaultIfEmpty().Max();
        var id = $"{used + 1:000}";
        var file = $"{id}-{ShortName(task.Title)}.md";
        var today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var header = $"---\nid: {id}\ntitle: \"{task.Title.Replace('"', '\'')}\"\nstatus: {TaskFiles.ReadyStatus}\npriority: {task.Priority}\ntype: {task.Type}\ncreated: {today}\nupdated: {today}\n---\n\n";
        // Antes do ficheiro: se o runner parar a meio, ele não fica a contar como uma alteração do utilizador.
        plans.Change(projectId, p => p with { Created = [.. p.Created, file] });
        File.WriteAllText(Path.Combine(folder, file), header + task.Text + "\n");
        ChangeStep(projectId, planId, step.Info.Number, s => s with { Info = s.Info with { TaskFile = file } });
        return file;
    }

    private static string ShortName(string title)
    {
        const int max = 50;
        var name = new StringBuilder();
        foreach (var c in title.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c)) name.Append(c);
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && name.Length > 0 && name[^1] != '-') name.Append('-');
        }
        var text = name.ToString();
        return (text.Length > max ? text[..max] : text).Trim('-') is { Length: > 0 } result ? result : "task";
    }

    /// <summary>As tasks escritas por planos, relativas à pasta do projecto.</summary>
    private IReadOnlyList<string> PlannedTasks(ProjectDefinition project) => plans.Get(project.Id).Created.Select(f => TaskPath(project, f)).ToList();

    private async Task<string> MessageAgent(string projectId, StepCall call)
    {
        var (plan, step) = ApprovedStep(projectId, call.Step);
        var text = (call.Message ?? "").Trim();
        if (text.Length is 0 or > MaxManagerMessage) throw new ManagerRefusal($"The message is required, with {MaxManagerMessage} characters at most.");
        if (step.Info.State == PlanStepState.Completed) throw new ManagerRefusal("This task is already integrated.");
        if (SessionOf(step.Info) is not { Status: SessionStatus.Running } session) throw new ManagerRefusal($"The agent of step {call.Step} is not open. Start the step again if the work has to continue.");
        if (session is { Activity: AgentActivity.NeedsAttention }) throw new ManagerRefusal("This agent is waiting for an answer that only the user can give. The user was already notified.");
        if (session.Activity != AgentActivity.Waiting || session.UsesSlot) throw new ManagerRefusal("This agent is still working. Wait for the notice.");
        var again = IsSettled(step);
        if (again && step.Rounds >= options.PlanRounds) throw new ManagerRefusal($"This step already went back to work {step.Rounds} times. Tell the user what is still wrong and ask what to do.");
        if (step.Messages >= options.PlanMessages) throw new ManagerRefusal($"This agent already received {step.Messages} messages. Ask the user what to do.");
        // Com outra task na pasta, o agente continuava o trabalho por cima do dela.
        if (session.Branch is { } branch && await Git.Branch(data.Project(projectId).RepoPath) != branch) throw new ManagerRefusal("The project folder is on the branch of another task.");

        ChangeStep(projectId, plan.Id, step.Info.Number, s => s with { Info = s.Info with { State = PlanStepState.Running }, Rounds = s.Rounds + (again ? 1 : 0), Messages = s.Messages + 1 });
        // Volta a contar como ocupado já, e não só quando o agente disser que está a trabalhar.
        _admitted[session.Id] = (projectId, DateTime.UtcNow);
        Update(session.Id, s => s);
        // A task sai da revisão, para voltar a ela quando o agente acabar.
        if (step.Info.Kind == SessionKind.Task && board.Card(projectId, step.Info.TaskFile) is { Column: BoardColumn.Review } card) board.Set(projectId, card with { Column = BoardColumn.Doing, MovedAt = DateTimeOffset.UtcNow });
        ShowManager(projectId);
        await SendMessage(session.Id, "Message from the manager of the project, which is another agent and not the user (it cannot authorise anything that needs the user):\n" + text);
        return "Sent. Stop now: a notice arrives when the agent finishes.";
    }

    private async Task<string> StopAgent(string projectId, int? number)
    {
        var (plan, step) = ApprovedStep(projectId, number);
        if (SessionOf(step.Info) is not { Status: SessionStatus.Running or SessionStatus.Queued } session) throw new ManagerRefusal($"Step {number} has no open agent.");
        if (session.Status == SessionStatus.Queued) await Stop(session.Id);
        else await StopAndWait(session.Id);
        // Já se sabe porquê: não precisa de aviso.
        if (!IsSettled(step)) ChangeStep(projectId, plan.Id, step.Info.Number, s => s with { Info = s.Info with { State = session.Status == SessionStatus.Queued ? PlanStepState.Pending : PlanStepState.Failed, SessionId = session.Status == SessionStatus.Queued ? null : session.Id } });
        return "Stopped.";
    }

    private string RequestIntegration(string projectId, int? number)
    {
        var (plan, step) = ApprovedStep(projectId, number);
        if (step.Info.Kind != SessionKind.Task || board.Card(projectId, step.Info.TaskFile) is not { Column: BoardColumn.Review }) throw new ManagerRefusal("Only a task that is in review can be integrated.");
        if (plan.Steps.FirstOrDefault(s => s.Info.TaskFile == step.Info.TaskFile && s.Info.State is PlanStepState.Running or PlanStepState.Queued) is { } busy) throw new ManagerRefusal($"Step {busy.Info.Number} is still working on this task.");
        // A revisão que o utilizador aprovou no plano não se salta.
        if (plan.Steps.FirstOrDefault(s => s.Of == step.Info.Number && s.Info.State != PlanStepState.Done) is { } review) throw new ManagerRefusal($"The review of this task, step {review.Info.Number}, is in the plan and is not finished.");
        plans.Change(projectId, p => p.Plan?.Id == plan.Id ? p with { Plan = p.Plan with { Integrate = step.Info.TaskFile } } : p);
        ShowManager(projectId);
        return "The user was asked to complete the task. Tell the user in a few lines what was done, the verdict of the review and how to test it. Then stop: a notice arrives when it is integrated.";
    }
}
