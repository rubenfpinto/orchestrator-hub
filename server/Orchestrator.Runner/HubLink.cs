using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR.Client;
using Orchestrator.Contracts;
using Orchestrator.Runner.Sessions;
using Orchestrator.Runner.Terminal;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner;

/// <summary>
/// Mantém a ligação ao Hub, sempre de dentro para fora (funciona atrás de NAT e CGNAT, sem abrir portas).
/// Se a ligação cair, os agentes continuam a trabalhar.
/// </summary>
public sealed class HubLink(Pairing pairing, RunnerOptions options, LocalData data, SessionManager sessions, Accounts accounts, ModelCatalog models, Prompts prompts, Roles roles, TaskChoices choices, AgentLimits limits, TaskBoard board, ManagerPlans plans, ILogger<HubLink> log) : BackgroundService
{
    private const int MaxRetrySeconds = 30;
    private static readonly TimeSpan ReserveTimeout = TimeSpan.FromSeconds(5);
    private static readonly string Version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    /// <summary>Uma só fila de saída, para o Hub receber tudo pela ordem em que aconteceu.</summary>
    private readonly Channel<Func<HubConnection, Task>> _outbox = Channel.CreateUnbounded<Func<HubConnection, Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _snapshotLock = new();
    private string? _lastSnapshot;

    private sealed class RetryForever : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext context) => Delay(context.PreviousRetryCount);
    }

    private static TimeSpan Delay(long attempt) =>
        TimeSpan.FromSeconds(Math.Min(MaxRetrySeconds, Math.Pow(2, Math.Min(attempt, 5))) + Random.Shared.NextDouble());

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        sessions.Load();
        await using var connection = new HubConnectionBuilder()
            .WithUrl(pairing.HubUrl.TrimEnd('/') + HubRoutes.Runner, o => o.Headers["Authorization"] = $"Bearer {pairing.TeamId}.{pairing.Token}")
            .WithAutomaticReconnect(new RetryForever())
            .Build();
        Register(connection);
        connection.Reconnected += _ => { PublishSnapshot(force: true); return Task.CompletedTask; };
        connection.Reconnecting += _ => { log.LogWarning("Connection to the hub lost; reconnecting"); return Task.CompletedTask; };
        sessions.Changed += session => Post(c => c.SendAsync(nameof(IRunnerHub.SessionChanged), session));
        board.Changed += () => PublishSnapshot(force: false);
        plans.Changed += () => PublishSnapshot(force: false);
        sessions.Output += (id, seq, text) => Post(c => c.SendAsync(nameof(IRunnerHub.TerminalOutput), id, seq, text));

        sessions.ReserveAccount = (account, id) => Reserve(connection, account, id);

        await Connect(connection, stoppingToken);
        _ = FindAccounts();
        PublishSnapshot(force: true);
        await Task.WhenAll(
            SendOutbox(connection, stoppingToken),
            Repeat(TimeSpan.FromMilliseconds(options.ActivityPollMilliseconds), sessions.RefreshActivity, stoppingToken),
            Repeat(TimeSpan.FromMilliseconds(options.ActivityPollMilliseconds), sessions.AdvanceQueue, stoppingToken),
            Repeat(TimeSpan.FromMilliseconds(options.ActivityPollMilliseconds), async () => { await sessions.RefreshBoard(); await sessions.RefreshPlans(); }, stoppingToken),
            Repeat(TimeSpan.FromMilliseconds(options.ActivityPollMilliseconds), sessions.AnswerManagers, stoppingToken),
            Repeat(TimeSpan.FromMilliseconds(options.UsagePollMilliseconds), sessions.RefreshUsage, stoppingToken),
            Repeat(TimeSpan.FromSeconds(options.SnapshotSeconds), () => PublishSnapshot(force: false), stoppingToken));
    }

    private async Task Connect(HubConnection connection, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await connection.StartAsync(ct);
                log.LogInformation("Connected to {Hub}", pairing.HubUrl);
                return;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                if (e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized })
                    log.LogError("The hub rejected this PC. If the team was removed, pair it again.");
                else
                    log.LogWarning("Could not reach the hub: {Message}", e.Message);
                await Task.Delay(Delay(attempt), ct);
            }
        }
    }

    private void Post(Func<HubConnection, Task> message) => _outbox.Writer.TryWrite(message);

    private async Task SendOutbox(HubConnection connection, CancellationToken ct)
    {
        await foreach (var message in _outbox.Reader.ReadAllAsync(ct))
        {
            // Sem ligação não se guarda nada: ao voltar vai um retrato completo, e o browser volta a pedir o terminal.
            if (connection.State != HubConnectionState.Connected) continue;
            try
            {
                await message(connection);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Message not delivered: {Message}", e.Message);
            }
        }
    }

    private async Task FindAccounts()
    {
        try
        {
            await accounts.FindKeys();
            PublishSnapshot(force: false);
        }
        catch (CommandException e)
        {
            log.LogWarning("The accounts were not read: {Message}", e.Message);
        }
    }

    /// <summary>Null = sem resposta.</summary>
    private async Task<bool?> Reserve(HubConnection connection, string account, string sessionId)
    {
        if (connection.State != HubConnectionState.Connected) return null;
        using var timeout = new CancellationTokenSource(ReserveTimeout);
        try
        {
            return await connection.InvokeAsync<bool>(nameof(IRunnerHub.ReserveAccount), account, sessionId, timeout.Token);
        }
        catch (Exception e)
        {
            log.LogWarning("The hub did not confirm the account limit: {Message}", e.Message);
            return null;
        }
    }

    private Task Repeat(TimeSpan interval, Action action, CancellationToken ct) => Repeat(interval, () => { action(); return Task.CompletedTask; }, ct);

    private async Task Repeat(TimeSpan interval, Func<Task> action, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await action();
            }
            catch (Exception e)
            {
                log.LogWarning(e, "Periodic work failed");
            }
        }
    }

    private void PublishSnapshot(bool force)
    {
        lock (_snapshotLock) BuildAndPublish(force);
    }

    private void BuildAndPublish(bool force)
    {
        RunnerSnapshot snapshot;
        try
        {
            snapshot = BuildSnapshot();
        }
        catch (CommandException e)
        {
            // Um ficheiro de configuração a ser editado: tenta outra vez no próximo intervalo.
            log.LogWarning("Snapshot skipped: {Message}", e.Message);
            return;
        }
        var json = JsonSerializer.Serialize(snapshot);
        if (!force && json == _lastSnapshot) return;
        _lastSnapshot = json;
        Post(c => c.SendAsync(nameof(IRunnerHub.PublishSnapshot), snapshot));
    }

    private RunnerSnapshot BuildSnapshot() => new(
        Environment.MachineName,
        Version,
        data.Projects().Select(Info).ToList(),
        data.Agents().Where(a => CommandLine.IsInstalled(a.Value.Command)).Select(a => new AgentInfo(
            a.Key, a.Value.Label, a.Value.Models, a.Value.Efforts,
            a.Value.Profiles.OrderByDescending(p => p.Key == a.Value.DefaultProfile).Select(p => new ProfileInfo(p.Key, p.Value.Label, accounts.KnownKey(a.Key, p.Key))).ToList(),
            a.Value.DefaultProfile, !string.IsNullOrEmpty(a.Value.ConfigDirEnv), a.Value.ActivityHooks)).ToList(),
        sessions.Recent(),
        sessions.UsageToday,
        limits.Pc,
        sessions.UsageBefore,
        data.Settings().BoardCountdownSeconds,
        roles.List(),
        OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux");

    private ProjectInfo Info(ProjectDefinition project)
    {
        var tasks = Directory.Exists(project.RepoPath) ? TaskFiles.List(Path.Combine(project.RepoPath, data.DocsDir(project))) : [];
        return new(project.Id, project.DisplayName, project.Archived, tasks.Count,
        project.DefaultAgent, project.DefaultProfile, limits.Project(project.Id),
            tasks.Where(t => t.Status == TaskFiles.ReadyStatus).ToList(), board.Cards(project.Id), plans.Get(project.Id).Plan?.Info);
    }

    // ---------------------------------------------------------------- comandos

    private void Register(HubConnection connection)
    {
        connection.On(nameof(IRunnerClient.GetProject), (string id) => Command(() => GetProject(id)));
        connection.On(nameof(IRunnerClient.GetProjectFolders), () => Command(() => Task.FromResult(data.ProjectFolders())));
        connection.On(nameof(IRunnerClient.AddProject), (string folder) => Command(() => Change(() => Info(data.AddProject(folder)))));
        connection.On(nameof(IRunnerClient.ArchiveProject), (string id, bool archived) => Command(() => Change(() => Info(data.ArchiveProject(id, archived)))));
        connection.On(nameof(IRunnerClient.GetTask), (string id, string file) => Command(() =>
        {
            var project = data.Project(id);
            var task = TaskFiles.Read(Path.Combine(project.RepoPath, data.DocsDir(project)), file);
            return Task.FromResult(task with { LastChoice = choices.Get(id, file), LastReviewChoice = choices.Get(id, TaskChoices.Review) });
        }));
        connection.On(nameof(IRunnerClient.GetChanges), (string id, string? copy) => Command(async () => await ProjectFiles.Changes(await FilesOf(id, copy))));
        connection.On(nameof(IRunnerClient.GetFileChanges), (string id, string? copy, string path) => Command(async () => await ProjectFiles.Difference(await FilesOf(id, copy), path)));
        connection.On(nameof(IRunnerClient.GetFolder), (string id, string? copy, string folder) => Command(async () => await ProjectFiles.Folder(await FilesOf(id, copy), folder)));
        connection.On(nameof(IRunnerClient.GetFile), (string id, string? copy, string path) => Command(async () => await ProjectFiles.Read(await FilesOf(id, copy), path)));
        connection.On(nameof(IRunnerClient.GetModels), (string id, string agent, string profile) => Command(() => models.List(id, agent, profile)));
        connection.On(nameof(IRunnerClient.PreviewSession), (StartSessionRequest request) => Command(() => sessions.Preview(request)));
        connection.On(nameof(IRunnerClient.StartSession), (StartSessionRequest request) => Command(() => sessions.Start(request)));
        connection.On(nameof(IRunnerClient.ResumeSession), (string id) => Command(() => sessions.Resume(id)));
        connection.On(nameof(IRunnerClient.StopSession), (string id) => Command(async () =>
        {
            var session = await sessions.Stop(id);
            // Uma sessão que saiu da fila deixa de existir, e só um retrato completo diz isso.
            if (session.Status == SessionStatus.Queued) PublishSnapshot(force: true);
            return session;
        }));
        connection.On(nameof(IRunnerClient.OpenManager), (string id, bool fresh) => Command(() => sessions.OpenManager(id, fresh)));
        connection.On(nameof(IRunnerClient.GetPlan), (string id) => Command(() => Task.FromResult(sessions.GetPlan(id))));
        connection.On(nameof(IRunnerClient.ApprovePlan), (string id, string plan) => Command(() => sessions.ApprovePlan(id, plan)));
        connection.On(nameof(IRunnerClient.StopPlan), (string id, string plan) => Command(() => Task.FromResult(sessions.StopPlan(id, plan))));
        connection.On(nameof(IRunnerClient.MoveSessionToFront), (string id) => Command(() => Task.FromResult(sessions.MoveToFront(id))));
        connection.On(nameof(IRunnerClient.MoveTask), (string id, string file, BoardColumn? column) => Command(() => sessions.MoveTask(id, file, column)));
        connection.On(nameof(IRunnerClient.SetAgentLimit), (string? project, int max) => Command(() => Change(() => limits.Set(project is null ? null : data.Project(project).Id, max))));
        connection.On(nameof(IRunnerClient.GetChat), (string id, long? before, long? after) => Command(() => Task.FromResult(sessions.Chat(id, before, after))));
        connection.On(nameof(IRunnerClient.GetAgentRequest), (string id, string request) => Command(() => Task.FromResult(sessions.AgentRequest(id, request))));
        connection.On(nameof(IRunnerClient.AnswerAgentRequest), (string id, string request, RequestAnswer answer) => Command(() => sessions.Answer(id, request, answer)));
        connection.On(nameof(IRunnerClient.GetCopy), (string id) => Command(() => sessions.GetCopy(id)));
        connection.On(nameof(IRunnerClient.MergeCopy), (string id) => Command(() => sessions.MergeCopy(id)));
        connection.On(nameof(IRunnerClient.RemoveCopy), (string id, bool force) => Command(() => sessions.RemoveCopy(id, force)));
        connection.On(nameof(IRunnerClient.GetAccounts), (bool refresh) => Command(() => accounts.List(refresh)));
        connection.On(nameof(IRunnerClient.StartLogin), (string agent, string profile) => Command(() => sessions.StartLogin(agent, profile)));
        connection.On(nameof(IRunnerClient.CreateProfile), (string agent, string label) => Command(() => Change(() => data.CreateProfile(agent, label))));
        connection.On(nameof(IRunnerClient.RenameProfile), (string agent, string profile, string label) => Command(() => Change(() => data.RenameProfile(agent, profile, label))));
        connection.On(nameof(IRunnerClient.SetDefaultProfile), (string agent, string profile) => Command(() => Change(() => data.SetDefaultProfile(agent, profile))));
        connection.On(nameof(IRunnerClient.GetRole), (string role) => Command(() => Task.FromResult(roles.Detail(role))));
        connection.On(nameof(IRunnerClient.SaveRole), (string role, RoleChange change) => Command(() => Change(() => roles.Save(role, change))));
        connection.On(nameof(IRunnerClient.RestoreRole), (string role) => Command(() => Change(() => roles.Restore(role))));
        connection.On(nameof(IRunnerClient.AttachTerminal), (string id) => Command(() => sessions.Attach(id)));
        connection.On(nameof(IRunnerClient.DetachTerminal), (string id) => sessions.Detach(id));
        connection.On(nameof(IRunnerClient.SendInput), (string id, string text) => sessions.WriteFromUser(id, text));
        connection.On(nameof(IRunnerClient.ResizeTerminal), (string id, int columns, int rows) => sessions.Resize(id, columns, rows));
    }

    /// <summary>Altera os dados locais e mostra-o logo, sem esperar pelo próximo intervalo.</summary>
    private Task<T> Change<T>(Func<T> change)
    {
        var result = change();
        PublishSnapshot(force: false);
        return Task.FromResult(result);
    }

    private async Task<ProjectFiles.Place> FilesOf(string projectId, string? copySessionId)
    {
        var project = data.Project(projectId);
        if (copySessionId is not null)
        {
            var copy = sessions.CopyOf(projectId, copySessionId);
            return Directory.Exists(copy.Folder) ? new(copy.Folder, copy) : throw new CommandException(ErrorCodes.CopyNotFound);
        }
        return Directory.Exists(project.RepoPath) ? new(project.RepoPath, await sessions.TaskBranchOf(project)) : throw new CommandException(ErrorCodes.ProjectFolderMissing, project.DisplayName);
    }

    private async Task<ProjectDetail> GetProject(string id)
    {
        var project = data.Project(id);
        if (!Directory.Exists(project.RepoPath)) throw new CommandException(ErrorCodes.ProjectFolderMissing, project.DisplayName);
        var docs = Path.Combine(project.RepoPath, data.DocsDir(project));
        return new ProjectDetail(id, await Git.Branch(project.RepoPath),
            LocalData.ReadText(Path.Combine(docs, "CONTEXT.md")), LocalData.ReadText(Path.Combine(docs, "ROADMAP.md")), TaskFiles.List(docs),
            prompts.Categories(), project.DefaultCategories, data.Settings().PageSize);
    }

    private async Task<CommandResult<T>> Command<T>(Func<Task<T>> action)
    {
        try
        {
            return new CommandResult<T>(await action());
        }
        catch (CommandException e)
        {
            return new CommandResult<T>(default, e.Code, e.Detail);
        }
        catch (Exception e)
        {
            // O detalhe fica no log do PC: pode ter caminhos.
            log.LogError(e, "Command failed");
            return new CommandResult<T>(default, ErrorCodes.RunnerError);
        }
    }
}
