using System.Diagnostics;
using System.Text;
using System.Text.Json;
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
        _sessions = new SessionManager(options, data, new Prompts(data), program, NullLogger<SessionManager>.Instance);
        _link = new HubLink(pairing, options, data, _sessions, NullLogger<HubLink>.Instance);
    }

    /// <summary>A saída do projecto do runner: a pasta dos testes também o tem, mas com o Hub e tudo o resto.</summary>
    public static string ProgramDir { get; } =
        AppContext.BaseDirectory.Replace("Orchestrator.Tests", "Orchestrator.Runner");

    public static async Task<TestRunner> Start(TestHub hub, PairResponse team)
    {
        var runner = new TestRunner(WriteLocalData(hub), new Pairing(hub.Url, team.TeamId, team.Token));
        await runner._link.StartAsync(default);
        return runner;
    }

    /// <summary>Dados locais com um projecto e um agente a fingir (cmd.exe).</summary>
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
                    label = "Fake", command = "cmd", systemPrompt = "firstMessage", sessionId = "preset",
                    args = new { launch = new[] { new[] { "/k", "echo ready-%ORCH_TEST_SECRET%-%FAKE_HOME%" } }, resume = new[] { new[] { "/k", "echo resumed" } } },
                    configDirEnv = "FAKE_HOME",
                    profiles = new { @default = new { label = "Default", configDir = "profile-a" } },
                },
            },
        }));
        return new RunnerOptions { DataRoot = root, StateDir = Path.Combine(hub.Folder, "state"), ActivityPollMilliseconds = 100 };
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
        var start = new ProcessStartInfo(Path.Combine(TestRunner.ProgramDir, "Orchestrator.Runner.exe")) { UseShellExecute = false, CreateNoWindow = true };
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
public sealed class TerminalReader
{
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

    public async Task WaitFor(string expected)
    {
        for (var end = DateTime.UtcNow + Timeout; DateTime.UtcNow < end; await Task.Delay(50))
            lock (_text)
                if (_text.ToString().Contains(expected)) return;
        throw new TimeoutException($"\"{expected}\" not found in: {_text}");
    }
}
