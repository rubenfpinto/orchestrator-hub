using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Orchestrator.Contracts;
using Orchestrator.Runner.Hosting;
using Orchestrator.Runner.Terminal;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner.Sessions;

/// <summary>O que fica gravado em session.json. A pasta de trabalho e o ID do agente não saem do PC.</summary>
public sealed record StoredSession(SessionInfo Info, string WorkingDirectory, string? AgentSessionId);

public sealed class SessionManager(RunnerOptions options, LocalData data, Prompts prompts, HostProgram program, ILogger<SessionManager> log) : IDisposable
{
    private const int Columns = 120, Rows = 30;
    private const int MinColumns = 10, MaxColumns = 500, MinRows = 3, MaxRows = 300;
    private const int MaxValueLength = 100;
    /// <summary>Acima disto as instruções vão num ficheiro em vez de irem pela linha de comandos.</summary>
    private const int MaxPromptArgument = 20_000;
    private const string InstructionsFile = "instructions.md";

    private readonly ConcurrentDictionary<string, StoredSession> _sessions = new();
    private readonly ConcurrentDictionary<string, HostConnection> _live = new();
    private readonly Lock _lock = new();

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

    public IReadOnlyList<SessionInfo> Recent() =>
        _sessions.Values.Select(s => s.Info)
            .OrderByDescending(s => s.Status == SessionStatus.Running).ThenByDescending(s => s.CreatedAt)
            .Take(options.SessionHistory).ToList();

    private StoredSession Get(string id) =>
        _sessions.GetValueOrDefault(id) ?? throw new CommandException(ErrorCodes.SessionNotFound, id);

    private SessionInfo Update(string id, Func<SessionInfo, SessionInfo> change)
    {
        SessionInfo info;
        lock (_lock)
        {
            var current = Get(id);
            info = change(current.Info);
            if (info == current.Info) return info;
            Save(current with { Info = info });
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
            if (ActivityHook.Read(DirectoryOf(id)) is not { } state) continue;
            Update(id, s => s.Status == SessionStatus.Running ? s with { Activity = state.Activity, ActivityMessage = state.Message } : s);
        }
    }

    // ---------------------------------------------------------------- lançar

    public async Task<SessionInfo> Start(StartSessionRequest request)
    {
        var project = data.Project(request.ProjectId);
        if (!Directory.Exists(project.RepoPath)) throw new CommandException(ErrorCodes.ProjectFolderMissing, project.DisplayName);
        var (agent, profile) = Resolve(request.Agent, request.Profile);
        CheckValue(request.Model);
        CheckValue(request.Effort);

        var docsDir = data.DocsDir(project);
        var docsPath = Path.Combine(project.RepoPath, docsDir);
        TaskInfo? task = null;
        if (request.Kind is SessionKind.Task or SessionKind.Detail)
        {
            task = TaskFiles.Read(docsPath, request.TaskFile).Task;
            if (request.Kind == SessionKind.Task && task.Status == TaskFiles.NotReadyStatus) throw new CommandException(ErrorCodes.TaskNotReady, task.Title);
        }

        var id = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var directory = Directory.CreateDirectory(DirectoryOf(id)).FullName;
        var systemPrompt = prompts.BuildSystemPrompt(project, request.Kind, docsDir);
        var promptInFile = agent.SystemPrompt != "flag" || systemPrompt.Length > MaxPromptArgument;
        var instructions = Path.Combine(directory, InstructionsFile);
        File.WriteAllText(instructions, systemPrompt);

        var title = task is null ? project.DisplayName : $"{project.DisplayName} · {$"{task.Id} {task.Title}".Trim()}";
        var agentSessionId = agent.PresetsSessionId ? Guid.NewGuid().ToString() : null;
        var sharedWith = _sessions.Values
            .Where(s => s.Info.Status == SessionStatus.Running && string.Equals(s.WorkingDirectory, project.RepoPath, StringComparison.OrdinalIgnoreCase))
            .Select(s => s.Info.Title).ToList();
        var firstMessage = Prompts.BuildFirstMessage(new FirstMessageInput(
            request.Kind, docsDir, File.Exists(Path.Combine(docsPath, "CONTEXT.md")), request.TaskFile, task?.Title,
            promptInFile && systemPrompt.Length > 0 ? instructions : null, sharedWith));

        var arguments = CommandLine.Fill(agent.Args.Launch, new Dictionary<string, string?>
        {
            ["sessionId"] = agentSessionId,
            ["name"] = title,
            ["model"] = request.Model,
            ["effort"] = request.Effort,
            ["systemPrompt"] = promptInFile ? null : systemPrompt,
            ["firstMessage"] = firstMessage,
            ["mcpConfig"] = ProjectFile(project.Id, "mcp.json"),
            ["settings"] = WriteAgentSettings(agent, project.Id, directory),
        });

        var info = new SessionInfo
        {
            Id = id,
            ProjectId = project.Id,
            ProjectName = project.DisplayName,
            Title = title,
            Kind = request.Kind,
            TaskFile = request.TaskFile,
            Agent = request.Agent,
            Profile = request.Profile,
            Model = NullIfEmpty(request.Model),
            Effort = NullIfEmpty(request.Effort),
            Status = SessionStatus.Running,
            CreatedAt = DateTimeOffset.UtcNow,
            CanResume = agentSessionId is not null,
        };
        return await Launch(new StoredSession(info, project.RepoPath, agentSessionId), agent, profile, arguments);
    }

    public async Task<SessionInfo> Resume(string id)
    {
        var previous = Get(id);
        if (previous.Info.Status == SessionStatus.Running) throw new CommandException(ErrorCodes.SessionRunning, previous.Info.Title);
        if (previous.AgentSessionId is null || !Directory.Exists(previous.WorkingDirectory)) throw new CommandException(ErrorCodes.CannotResume, previous.Info.Title);
        // Duas sessões na mesma conversa do agente estragavam o histórico uma da outra.
        if (_sessions.Values.Any(s => s.Info.Status == SessionStatus.Running && s.AgentSessionId == previous.AgentSessionId))
            throw new CommandException(ErrorCodes.SessionRunning, previous.Info.Title);

        var (agent, profile) = Resolve(previous.Info.Agent, previous.Info.Profile);
        var newId = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var directory = Directory.CreateDirectory(DirectoryOf(newId)).FullName;
        var arguments = CommandLine.Fill(agent.Args.Resume, new Dictionary<string, string?>
        {
            ["sessionId"] = previous.AgentSessionId,
            ["model"] = previous.Info.Model,
            ["effort"] = previous.Info.Effort,
            ["mcpConfig"] = ProjectFile(previous.Info.ProjectId, "mcp.json"),
            ["settings"] = WriteAgentSettings(agent, previous.Info.ProjectId, directory),
        });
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
        };
        return await Launch(previous with { Info = info }, agent, profile, arguments);
    }

    private HostConnection Connect(string id) => _live[id] = new HostConnection(DirectoryOf(id), (seq, text) => Output?.Invoke(id, seq, text));

    private async Task<SessionInfo> Launch(StoredSession session, AgentDefinition agent, AgentProfile profile, IReadOnlyList<string> arguments)
    {
        var id = session.Info.Id;
        var directory = DirectoryOf(id);
        HostConnection? host = null;
        try
        {
            HostFiles.WriteLaunch(directory, new HostLaunch(CommandLine.Build(agent.Command, arguments), session.WorkingDirectory, Columns, Rows));
            // Grava antes de lançar: se o runner morrer a meio, o próximo encontra o host.
            lock (_lock) Save(session);
            program.Start(directory, BuildEnvironment(agent, profile));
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
        if (exit?.Detail is { } detail) log.LogError("Session {Id} failed: {Detail}", id, detail);
        Update(id, s => s with
        {
            Status = exit is null ? SessionStatus.Interrupted : exit.Error is null ? SessionStatus.Ended : SessionStatus.Failed,
            Activity = AgentActivity.Unknown,
            ActivityMessage = null,
            ExitCode = exit?.ExitCode,
            Error = exit?.Error,
            EndedAt = exit?.EndedAt ?? DateTimeOffset.UtcNow,
        });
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

    private string? ProjectFile(string projectId, string name)
    {
        var file = Path.Combine(data.ProjectDir(projectId), name);
        return File.Exists(file) ? file : null;
    }

    private string? WriteAgentSettings(AgentDefinition agent, string projectId, string directory)
    {
        var projectFile = ProjectFile(projectId, "settings.json");
        if (!agent.ActivityHooks) return projectFile;
        var file = Path.Combine(directory, "agent-settings.json");
        File.WriteAllText(file, ActivityHook.BuildSettings(projectFile is null ? null : File.ReadAllText(projectFile), program.Executable, directory));
        return file;
    }

    private Dictionary<string, string> BuildEnvironment(AgentDefinition agent, AgentProfile profile)
    {
        var remove = data.Settings().EnvRemove.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (!remove.Contains((string)e.Key)) environment[(string)e.Key] = (string?)e.Value ?? "";
        if (data.ConfigDir(profile) is { } configDir)
            environment[agent.ConfigDirEnv ?? throw new CommandException(ErrorCodes.InvalidRequest, agent.Label)] = configDir;
        return environment;
    }

    // ---------------------------------------------------------------- terminal

    public SessionInfo Stop(string id)
    {
        var session = Get(id);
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
            ActivityHook.Handle(DirectoryOf(id), """{"hook_event_name":"UserPromptSubmit"}""");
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

public static class Git
{
    private const int TimeoutMilliseconds = 5000;

    public static async Task<string?> Branch(string repository)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("git", ["branch", "--show-current"])
            {
                WorkingDirectory = repository, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            })!;
            using var timeout = new CancellationTokenSource(TimeoutMilliseconds);
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            return NullIfBlank(output);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or OperationCanceledException or IOException)
        {
            return null;
        }
    }

    private static string? NullIfBlank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
