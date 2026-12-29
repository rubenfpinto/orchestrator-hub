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
public sealed class HubLink(Pairing pairing, RunnerOptions options, LocalData data, SessionManager sessions, ILogger<HubLink> log) : BackgroundService
{
    private const int MaxRetrySeconds = 30;
    private static readonly string Version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    /// <summary>Uma só fila de saída, para o Hub receber tudo pela ordem em que aconteceu.</summary>
    private readonly Channel<Func<HubConnection, Task>> _outbox = Channel.CreateUnbounded<Func<HubConnection, Task>>(new UnboundedChannelOptions { SingleReader = true });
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
        sessions.Output += (id, seq, text) => Post(c => c.SendAsync(nameof(IRunnerHub.TerminalOutput), id, seq, text));

        await Connect(connection, stoppingToken);
        PublishSnapshot(force: true);
        await Task.WhenAll(
            SendOutbox(connection, stoppingToken),
            Repeat(TimeSpan.FromMilliseconds(options.ActivityPollMilliseconds), sessions.RefreshActivity, stoppingToken),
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

    private async Task Repeat(TimeSpan interval, Action action, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                log.LogWarning(e, "Periodic work failed");
            }
        }
    }

    private void PublishSnapshot(bool force)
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
        data.Projects().Select(p => new ProjectInfo(
            p.Id, p.DisplayName, p.Archived,
            Directory.Exists(p.RepoPath) ? TaskFiles.Count(Path.Combine(p.RepoPath, data.DocsDir(p))) : 0,
            p.DefaultAgent, p.DefaultProfile)).ToList(),
        data.Agents().Where(a => CommandLine.IsInstalled(a.Value.Command)).Select(a => new AgentInfo(
            a.Key, a.Value.Label, a.Value.Models, a.Value.Efforts,
            a.Value.Profiles.OrderByDescending(p => p.Key == a.Value.DefaultProfile).Select(p => new ProfileInfo(p.Key, p.Value.Label)).ToList())).ToList(),
        sessions.Recent());

    // ---------------------------------------------------------------- comandos

    private void Register(HubConnection connection)
    {
        connection.On(nameof(IRunnerClient.GetProject), (string id) => Command(() => GetProject(id)));
        connection.On(nameof(IRunnerClient.GetTask), (string id, string file) => Command(() =>
        {
            var project = data.Project(id);
            return Task.FromResult(TaskFiles.Read(Path.Combine(project.RepoPath, data.DocsDir(project)), file));
        }));
        connection.On(nameof(IRunnerClient.StartSession), (StartSessionRequest request) => Command(() => Task.FromResult(sessions.Start(request))));
        connection.On(nameof(IRunnerClient.ResumeSession), (string id) => Command(() => Task.FromResult(sessions.Resume(id))));
        connection.On(nameof(IRunnerClient.StopSession), (string id) => Command(() => Task.FromResult(sessions.Stop(id))));
        connection.On(nameof(IRunnerClient.AttachTerminal), (string id) => Command(() => Task.FromResult(sessions.Attach(id))));
        connection.On(nameof(IRunnerClient.DetachTerminal), (string id) => sessions.Detach(id));
        connection.On(nameof(IRunnerClient.SendInput), (string id, string text) => sessions.Write(id, text));
        connection.On(nameof(IRunnerClient.ResizeTerminal), (string id, int columns, int rows) => sessions.Resize(id, columns, rows));
    }

    private async Task<ProjectDetail> GetProject(string id)
    {
        var project = data.Project(id);
        if (!Directory.Exists(project.RepoPath)) throw new CommandException(ErrorCodes.ProjectFolderMissing, project.DisplayName);
        var docs = Path.Combine(project.RepoPath, data.DocsDir(project));
        return new ProjectDetail(id, await Git.Branch(project.RepoPath),
            LocalData.ReadText(Path.Combine(docs, "CONTEXT.md")), LocalData.ReadText(Path.Combine(docs, "ROADMAP.md")), TaskFiles.List(docs));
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
