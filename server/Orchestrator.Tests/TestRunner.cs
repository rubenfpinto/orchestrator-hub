using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Orchestrator.Contracts;
using Orchestrator.Runner;
using Orchestrator.Runner.Hosting;
using Orchestrator.Runner.Sessions;
using Orchestrator.Runner.Setup;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Tests;

/// <summary>Um runner dentro do processo dos testes. Os agentes correm nos hosts verdadeiros.</summary>
public sealed class TestRunner : IAsyncDisposable
{
    private readonly HubLink _link;
    private readonly SessionManager _sessions;
    public RunnerOptions Options { get; }

    private TestRunner(RunnerOptions options, Pairing pairing)
    {
        Options = options;
        var data = new LocalData(options);
        var program = new HostProgram(options, NullLogger<HostProgram>.Instance, ProgramDir);
        var accounts = new Accounts(data, NullLogger<Accounts>.Instance);
        var prompts = new Prompts(data);
        var roles = new Roles(data);
        var models = new ModelCatalog(data, accounts);
        var choices = new TaskChoices(options);
        var limits = new AgentLimits(options);
        var board = new TaskBoard(options);
        var plans = new ManagerPlans(options);
        _sessions = new SessionManager(options, data, prompts, choices, limits, new UsageHistory(options), board, plans, accounts, models, roles, program, NullLogger<SessionManager>.Instance);
        _link = new HubLink(pairing, options, data, _sessions, accounts, models, prompts, roles, choices, limits, board, plans, NullLogger<HubLink>.Instance);
    }

    /// <summary>A saída do projecto do runner: a pasta dos testes também o tem, mas com o Hub e tudo o resto.</summary>
    public static string ProgramDir { get; } =
        AppContext.BaseDirectory.Replace("Orchestrator.Tests", "Orchestrator.Runner");

    public static string Program { get; } = Path.Combine(ProgramDir, HostProgram.ExecutableName);

    public static async Task<TestRunner> Start(TestHub hub, PairResponse team, RunnerOptions? options = null)
    {
        var runner = new TestRunner(options ?? WriteLocalData(hub), new Pairing(hub.Url, team.TeamId, team.Token));
        await runner._link.StartAsync(default);
        return runner;
    }

    /// <summary>Dados locais com um projecto e um agente a fingir (a shell).</summary>
    public static RunnerOptions WriteLocalData(TestHub hub)
    {
        var root = Path.Combine(hub.Folder, "local");
        var repo = Path.Combine(hub.Folder, "repo");
        void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        Write(Path.Combine(repo, "docs", "CONTEXT.md"), "# Demo");
        Write(Path.Combine(repo, "docs", "tasks", "001-ready.md"), "---\nid: 001\ntitle: Ready task\nstatus: pronta # comment\n---\nBody");
        Write(Path.Combine(repo, "docs", "tasks", "002-idea.md"), "# Just an idea");
        Write(Path.Combine(root, "settings.json"), """{ "docsDirs": ["docs", ""], "envRemove": ["ORCH_TEST_SECRET"] }""");
        Write(Path.Combine(root, "global", "core.md"), "# Core rules");
        Write(Path.Combine(root, "projects", "demo", "project.json"), JsonSerializer.Serialize(new { name = "Demo", repoPath = repo }));
        Write(Path.Combine(root, "agents.json"), JsonSerializer.Serialize(new
        {
            agents = new
            {
                fake = new
                {
                    label = "Fake", command = TestShell.Command, systemPrompt = "firstMessage", sessionId = "preset", usage = "claude-transcript",
                    args = new { launch = new[] { TestShell.Start("ready", "ORCH_TEST_SECRET", "FAKE_HOME") }, resume = new[] { TestShell.Start("resumed") },
                        login = new[] { TestShell.Start("login", variable: "FAKE_HOME") }, status = new[] { TestShell.Show("FAKE_HOME", "account.json") } },
                    notes = "kept as it is: ação",
                    configDirEnv = "FAKE_HOME",
                    profiles = new { @default = new { label = "Default", configDir = "profile-a" } },
                },
            },
        }));
        return new RunnerOptions { DataRoot = root, StateDir = Path.Combine(hub.Folder, "state"), ActivityPollMilliseconds = 100, UsagePollMilliseconds = 100, SnapshotSeconds = 1, AgentsPerPc = Limits.Highest, AgentsPerProject = Limits.Highest };
    }

    public async ValueTask DisposeAsync()
    {
        await _link.StopAsync(default);
        _link.Dispose();
        _sessions.Dispose();
    }
}

/// <summary>O programa do runner num processo à parte, para o poder matar.</summary>
public sealed class RunnerProcess : IDisposable
{
    private readonly Process _process;

    public RunnerProcess(RunnerOptions options)
    {
        var start = new ProcessStartInfo(TestRunner.Program) { UseShellExecute = false, CreateNoWindow = true };
        LocalDataSetup.SaveDataRoot(options.SettingsFile, options.DataRoot);
        start.Environment["Runner__StateDir"] = options.StateDir;
        start.Environment["Runner__ActivityPollMilliseconds"] = "100";
        _process = Process.Start(start)!;
    }

    /// <summary>Mata só o runner, sem aviso e sem tocar nos processos que ele lançou.</summary>
    public void Dispose()
    {
        _process.Kill();
        _process.WaitForExit();
        _process.Dispose();
    }
}

/// <summary>Junta o conteúdo do terminal como o browser: retrato inicial mais os pedaços com Seq maior.</summary>
public sealed partial class TerminalReader
{
    /// <summary>Títulos da janela, cores e movimentos do cursor: o Windows pode pô-los no meio de qualquer texto.</summary>
    [GeneratedRegex(@"\x1b\][^\x07\x1b]*(\x07|\x1b\\)|\x1b\[[0-9;?]*[ -/]*[@-~]")]
    private static partial Regex Sequences();

    public static string Plain(string terminal) => Sequences().Replace(terminal, "");

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private readonly StringBuilder _text = new();
    private readonly List<(long Seq, string Data)> _early = [];
    private long _last = -1;

    public void Output(long seq, string data)
    {
        lock (_text)
        {
            if (_last < 0) _early.Add((seq, data));
            else if (seq > _last) (_, _last) = (_text.Append(data), seq);
        }
    }

    public void Begin(TerminalSnapshot snapshot)
    {
        lock (_text)
        {
            _text.Append(snapshot.Data);
            _last = snapshot.Seq;
            foreach (var (seq, data) in _early.Where(e => e.Seq > snapshot.Seq)) (_, _last) = (_text.Append(data), seq);
        }
    }

    public bool Shows(string expected)
    {
        lock (_text) return Plain(_text.ToString()).Contains(expected);
    }

    public async Task WaitFor(string expected)
    {
        for (var end = DateTime.UtcNow + Timeout; DateTime.UtcNow < end; await Task.Delay(50))
            if (Shows(expected)) return;
        throw new TimeoutException($"\"{expected}\" not found in: {_text}");
    }
}
