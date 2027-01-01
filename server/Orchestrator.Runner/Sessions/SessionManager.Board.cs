using System.Collections.Concurrent;
using Orchestrator.Contracts;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner.Sessions;

/// <summary>
/// As tasks na pasta do projecto. Cada uma tem o seu branch e a pasta só pode estar num, por isso corre uma de cada vez,
/// até ser integrada. Em paralelo só a pedido: nesse caso partilha o branch da que já está a correr.
/// </summary>
public sealed partial class SessionManager
{
    private static readonly TimeSpan StopTime = TimeSpan.FromSeconds(20);
    /// <summary>O que já se verificou de cada task, para não perguntar ao git a cada volta.</summary>
    private readonly ConcurrentDictionary<(string Project, string File), (string Session, int Turns, SessionStatus Status, AgentActivity Activity)> _settled = new();
    /// <summary>Quantas vezes cada agente começou a trabalhar. Sem isto, uma vez mais curta do que o intervalo entre verificações passava despercebida.</summary>
    private readonly ConcurrentDictionary<string, int> _turns = new();
    /// <summary>Como estava o cartão antes de a sessão ficar com a pasta. Null = não estava no quadro.</summary>
    private readonly ConcurrentDictionary<string, BoardCard?> _claims = new();

    private static bool UsesTaskBranch(StartSessionRequest request) => request.Kind is SessionKind.Task or SessionKind.Review && !request.Isolated;

    private static bool IsActive(BoardCard card) => card is { Started: true, Column: BoardColumn.Doing or BoardColumn.Review };

    private string TaskPath(ProjectDefinition project, string file) => string.Join('/', new[] { data.DocsDir(project), "tasks", file }.Where(p => p.Length > 0));

    private IEnumerable<SessionInfo> SessionsOfTask(string projectId, string file) => _sessions.Values.Select(s => s.Info)
        .Where(s => s.ProjectId == projectId && s.TaskFile == file && s.Copy is null && (s.Kind is SessionKind.Task or SessionKind.Review));

    private bool FolderIsBusy(StartSessionRequest request) => UsesTaskBranch(request) && !request.Parallel && OthersInFolder(request);

    private bool OthersInFolder(StartSessionRequest request)
    {
        var folder = data.Project(request.ProjectId).RepoPath;
        // Quem já partilha o branch com esta task não a impede: a pasta está no sítio certo para as duas.
        var shared = board.Card(request.ProjectId, request.TaskFile) is { } own && IsActive(own) ? own.Branch : null;
        return board.Cards(request.ProjectId).Any(c => c.File != request.TaskFile && IsActive(c) && (shared is null || c.Branch != shared))
            || _sessions.Values.Any(s => IsWorkingIn(s, folder) && s.Info.TaskFile != request.TaskFile && (shared is null || s.Info.Branch != shared));
    }

    private static BoardColumn ColumnOf(StartSessionRequest request) => request.Kind == SessionKind.Review ? BoardColumn.Review : BoardColumn.Doing;

    private static BoardCard NewCard(TaskInfo task) => new(task.File, task.Id, task.Title, BoardColumn.Todo, null, null, false, DateTimeOffset.UtcNow);

    /// <summary>A partir daqui a pasta é desta task.</summary>
    private void Claim(string id, StartSessionRequest request)
    {
        if (!UsesTaskBranch(request)) return;
        var card = board.Card(request.ProjectId, request.TaskFile);
        _claims[id] = card;
        var project = data.Project(request.ProjectId);
        card ??= NewCard(TaskFiles.Read(Path.Combine(project.RepoPath, data.DocsDir(project)), request.TaskFile).Task);
        board.Set(request.ProjectId, card with { Column = ColumnOf(request), Started = true, MovedAt = DateTimeOffset.UtcNow });
    }

    /// <summary>O agente não arrancou: o quadro volta ao que era.</summary>
    private void Unclaim(string id, StartSessionRequest request)
    {
        if (!_claims.TryRemove(id, out var before)) return;
        if (before is null) board.Remove(request.ProjectId, request.TaskFile!);
        else board.Set(request.ProjectId, before.Started ? before : before with { Column = BoardColumn.Todo });
    }

    private void ShowInQueue(LaunchPlan plan)
    {
        if (!UsesTaskBranch(plan.Request)) return;
        var card = board.Card(plan.Project.Id, plan.Task!.File) ?? NewCard(plan.Task);
        board.Set(plan.Project.Id, card with { Column = ColumnOf(plan.Request), MovedAt = DateTimeOffset.UtcNow });
    }

    private void LeaveQueue(SessionInfo info)
    {
        if (info.TaskFile is not null && board.Card(info.ProjectId, info.TaskFile) is { Started: false } card) board.Set(info.ProjectId, card with { Column = BoardColumn.Todo });
    }

    /// <summary>O branch em que a task vai trabalhar. Null = o projecto não está no git.</summary>
    private async Task<TaskBranch?> PlanBranch(LaunchPlan plan)
    {
        var (request, project) = (plan.Request, plan.Project);
        if (request.Parallel && OthersInFolder(request))
        {
            // Junta-se ao que está a decorrer, sem mudar a pasta de branch.
            var current = await Git.Branch(project.RepoPath);
            return current is null ? null : new TaskBranch(current, board.BaseOf(project.Id, current));
        }
        var existing = board.Card(project.Id, request.TaskFile) is { Branch: { } name, BaseBranch: { } origin } ? new TaskBranch(name, origin) : null;
        return await TaskBranches.Plan(project.RepoPath, data.CopiesDir(project), request.TaskFile!, existing, branch => board.BaseOf(project.Id, branch));
    }

    private Task<LaunchPlan> EnterBranch(LaunchPlan plan) => OneAtATime(async () =>
    {
        var (request, project) = (plan.Request, plan.Project);
        if (await PlanBranch(plan) is not { } branch) return plan;
        // Sem origem conhecida é o branch do utilizador, partilhado a pedido dele: não se muda nem se integra nada.
        if (branch.Base is not null) await TaskBranches.Prepare(project.RepoPath, branch, TaskPath(project, request.TaskFile!), PlannedTasks(project));
        if (board.Card(project.Id, request.TaskFile) is { } card) board.Set(project.Id, card with { Branch = branch.Base is null ? null : branch.Name, BaseBranch = branch.Base });
        return plan with { Branch = branch };
    });

    /// <summary>Quando o agente acaba o trabalho de uma task, ela passa para "Em revisão". O revisor só é lançado a pedido.</summary>
    public async Task RefreshBoard()
    {
        var projects = data.Projects().ToDictionary(p => p.Id);
        foreach (var projectId in board.Projects())
        {
            if (!projects.TryGetValue(projectId, out var project) || !Directory.Exists(project.RepoPath)) continue;
            var cards = board.Cards(projectId);
            foreach (var card in cards)
            {
                var old = card.Column == BoardColumn.Done && card.MovedAt < DateTimeOffset.UtcNow.AddDays(-options.DoneDays);
                // Com outra task a correr, a pasta está noutro branch, onde o ficheiro pode não existir.
                var gone = card is { Column: BoardColumn.Todo, Branch: null } && !cards.Any(IsActive) && !File.Exists(Path.Combine(project.RepoPath, TaskPath(project, card.File)));
                if (old || gone) board.Remove(projectId, card.File);
                else if (card is { Column: BoardColumn.Doing, Started: true } && await HasFinished(project, card)
                    && board.Card(projectId, card.File) == card) board.Set(projectId, card with { Column = BoardColumn.Review, MovedAt = DateTimeOffset.UtcNow });
            }
        }
    }

    private async Task<bool> HasFinished(ProjectDefinition project, BoardCard card)
    {
        var key = (project.Id, card.File);
        // Lidas antes das sessões: se o agente recomeçar a meio, a próxima volta verifica outra vez.
        var turns = _turns.ToDictionary();
        var session = SessionsOfTask(project.Id, card.File).Where(s => s.Kind == SessionKind.Task).MaxBy(s => s.CreatedAt);
        if (session is null || session.UsesSlot || _admitted.ContainsKey(session.Id) || _launching.ContainsKey(session.Id)
            || session.Status == SessionStatus.Queued || session.Status == SessionStatus.Running && session.Activity != AgentActivity.Waiting)
        {
            _settled.TryRemove(key, out _);
            return false;
        }
        var state = (session.Id, turns.GetValueOrDefault(session.Id), session.Status, session.Activity);
        if (_settled.TryGetValue(key, out var seen) && seen == state) return false;
        _settled[key] = state;
        if (card is not { Branch: { } branch, BaseBranch: { } origin }) return session.Status == SessionStatus.Ended;
        try
        {
            return await TaskBranches.IsFinished(project.RepoPath, new TaskBranch(branch, origin), TaskPath(project, card.File), PlannedTasks(project));
        }
        catch (GitException e)
        {
            log.LogWarning("The branch of task {File} was not checked: {Message}", card.File, e.Message);
            return false;
        }
    }

    /// <summary>Muda uma task de coluna sem lançar nenhum agente. Null = tira do quadro.</summary>
    public async Task<string> MoveTask(string projectId, string file, BoardColumn? column)
    {
        var project = data.Project(projectId);
        var card = board.Card(projectId, file);
        if (column == BoardColumn.Done) await CompleteTask(project, card ?? throw new CommandException(ErrorCodes.TaskNotStarted));
        else await Admission(() =>
        {
            card = board.Card(projectId, file);
            if (column is BoardColumn.Doing or BoardColumn.Review)
            {
                if (card is not { Started: true } || card.Column == BoardColumn.Done) throw new CommandException(ErrorCodes.TaskNotStarted);
                board.Set(projectId, card with { Column = column.Value, MovedAt = DateTimeOffset.UtcNow });
                return Task.FromResult(true);
            }
            if (SessionsOfTask(projectId, file).FirstOrDefault(s => s.Status is SessionStatus.Running or SessionStatus.Queued) is { } open) throw new CommandException(ErrorCodes.TaskHasAgent, open.Title);
            if (column is null)
            {
                board.Remove(projectId, file);
                return Task.FromResult(true);
            }
            var task = TaskFiles.Read(Path.Combine(project.RepoPath, data.DocsDir(project)), file).Task;
            if (task.Status != TaskFiles.ReadyStatus) throw new CommandException(ErrorCodes.TaskNotReady, task.Title);
            // O branch, se já houver, fica: a task continua nele quando voltar a ser lançada.
            board.Set(projectId, card is null || card.Column == BoardColumn.Done ? NewCard(task) : card with { Column = BoardColumn.Todo, Started = false, MovedAt = DateTimeOffset.UtcNow });
            return Task.FromResult(true);
        });
        return file;
    }

    private Task CompleteTask(ProjectDefinition project, BoardCard card) => Admission(async () =>
    {
        card = board.Card(project.Id, card.File) ?? card;
        if (!IsActive(card)) throw new CommandException(ErrorCodes.TaskNotStarted);
        var shared = card.Branch is not null && board.Cards(project.Id).Any(c => c.File != card.File && IsActive(c) && c.Branch == card.Branch);
        var own = SessionsOfTask(project.Id, card.File).Where(s => s.Status is SessionStatus.Running or SessionStatus.Queued).ToList();
        // Mudar a pasta de branch com alguém a trabalhar nela misturava o trabalho dele.
        var inFolder = shared ? [] : _sessions.Values.Where(s => IsWorkingIn(s, project.RepoPath)).Select(s => s.Info);
        if (own.Concat(inFolder).FirstOrDefault(s => s.UsesSlot || s.Status == SessionStatus.Queued || s.Activity == AgentActivity.NeedsAttention) is { } busy)
            throw new CommandException(ErrorCodes.TaskHasAgent, busy.Title);
        foreach (var session in own) await StopAndWait(session.Id);
        await OneAtATime(async () =>
        {
            var path = TaskPath(project, card.File);
            var message = $"Complete task {$"{card.Id} {card.Title}".Trim()}";
            if (!shared && card is { Branch: { } branch, BaseBranch: { } origin }) await TaskBranches.Integrate(project.RepoPath, new TaskBranch(branch, origin), path, PlannedTasks(project), message);
            else await TaskBranches.DeleteTask(project.RepoPath, path, message);
            return true;
        });
        plans.Change(project.Id, p => p.Created.Contains(card.File) ? p with { Created = p.Created.Where(f => f != card.File).ToList() } : p);
        board.Set(project.Id, card with { Column = BoardColumn.Done, Started = false, MovedAt = DateTimeOffset.UtcNow });
        return true;
    });

    private async Task StopAndWait(string id)
    {
        await Stop(id);
        for (var end = DateTime.UtcNow + StopTime; Get(id).Info.Status == SessionStatus.Running; await Task.Delay(100))
            if (DateTime.UtcNow > end) throw new CommandException(ErrorCodes.TaskHasAgent, Get(id).Info.Title);
    }

    /// <summary>Se a pasta do projecto estiver no branch de uma task, o que se compara é o trabalho todo dela.</summary>
    public async Task<CopyLocation?> TaskBranchOf(ProjectDefinition project) =>
        await Git.Branch(project.RepoPath) is { } branch && board.BaseOf(project.Id, branch) is { } origin
            ? new CopyLocation(project.RepoPath, project.RepoPath, project.RepoPath, branch, origin, origin) : null;
}
