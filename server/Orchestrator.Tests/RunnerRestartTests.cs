using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Orchestrator.Contracts;
using Orchestrator.Hub.Teams;
using Orchestrator.Runner;
using Orchestrator.Runner.Hosting;

namespace Orchestrator.Tests;

/// <summary>O processo do runner é morto e volta a arrancar com sessões a correr.</summary>
public sealed class RunnerRestartTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        for (var end = DateTime.UtcNow + Timeout; DateTime.UtcNow < end; await Task.Delay(50))
            if (condition()) return;
        throw new TimeoutException(what);
    }

    /// <summary>Um browser com o terminal de uma sessão aberto.</summary>
    private sealed class Browser(HubConnection connection, Guid teamId, string sessionId) : IAsyncDisposable
    {
        public TerminalReader Terminal { get; private set; } = new();

        public async Task Connect()
        {
            connection.On<Guid, string, long, string>(nameof(IAppClient.TerminalOutput), (_, id, seq, data) =>
            {
                if (id == sessionId) Terminal.Output(seq, data);
            });
            await connection.StartAsync();
        }

        public async Task<TerminalSnapshot> Open()
        {
            Terminal = new TerminalReader();
            var opened = await connection.InvokeAsync<CommandResult<TerminalSnapshot>>(nameof(AppHub.OpenTerminal), teamId, sessionId);
            Terminal.Begin(opened.Value!);
            return opened.Value!;
        }

        public Task Type(string line) => connection.InvokeAsync(nameof(AppHub.SendInput), teamId, sessionId, line + "\r");

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }

    private sealed record Setup(TestHub Hub, RunnerOptions Options, Guid TeamId)
    {
        public string DirectoryOf(string sessionId) => Path.Combine(Options.SessionsDir, sessionId);

        public async Task<SessionInfo> StartSession()
        {
            var response = await Hub.Http.PostAsJsonAsync($"/api/teams/{TeamId}/sessions", new StartSessionRequest("demo", SessionKind.Free, "fake", "default"));
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<SessionInfo>())!;
        }

        public async Task<Browser> OpenBrowser(string sessionId)
        {
            var browser = new Browser(Hub.BrowserConnection(), TeamId, sessionId);
            await browser.Connect();
            await browser.Open();
            await browser.Terminal.WaitFor("ready-");
            return browser;
        }

        public async Task<SessionInfo> WaitForSession(string id, SessionStatus status) =>
            (await Hub.WaitForTeam(t => t.Online && t.Sessions.Any(s => s.Id == id && s.Status == status))).Sessions.Single(s => s.Id == id);

        /// <summary>Lança, dentro do agente, um processo com um nome que mais ninguém tem.</summary>
        public async Task<string> StartChild(Browser browser)
        {
            var name = $"orch{Guid.NewGuid():N}"[..16];
            var file = Path.Combine(Hub.Folder, name + ".exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), file);
            await browser.Type($"start /b \"\" \"{file}\" -n 300 127.0.0.1 >nul");
            await WaitUntil(() => IsRunning(name), "The child process did not start");
            return name;
        }
    }

    private static bool IsRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    private static async Task<Setup> Prepare(TestHub hub)
    {
        await hub.CreateAccount();
        var team = await hub.PairTeam();
        var options = TestRunner.WriteLocalData(hub);
        new PairingStore(options).Save(new Pairing(hub.Url, team.TeamId, team.Token));
        return new Setup(hub, options, Guid.Parse(team.TeamId));
    }

    [Fact]
    public async Task Agent_keeps_working_while_the_runner_restarts()
    {
        await using var hub = await TestHub.Start();
        var setup = await Prepare(hub);
        SessionInfo session, exiting;
        string child;
        Browser browser;
        using (new RunnerProcess(setup.Options))
        {
            await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
            session = await setup.StartSession();
            exiting = await setup.StartSession();
            browser = await setup.OpenBrowser(session.Id);
            child = await setup.StartChild(browser);
            await browser.Type("ping -n 4 127.0.0.1 >nul & echo late-%OS%");
            await browser.Terminal.WaitFor("late-%OS%");
            await using var other = await setup.OpenBrowser(exiting.Id);
            await other.Type("ping -n 3 127.0.0.1 >nul & exit 7");
            // O runner morre já a seguir: o que se escreveu tem de já estar no agente.
            await other.Terminal.WaitFor("exit 7");
        }
        await using var _ = browser;
        var log = Path.Combine(setup.DirectoryOf(session.Id), "output.log");
        string Log()
        {
            using var reader = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return reader.ReadToEnd();
        }
        Assert.DoesNotContain("late-Windows_NT", Log());
        await hub.WaitForTeam(t => !t.Online);
        await WaitUntil(() => Log().Contains("late-Windows_NT"), "The agent stopped with the runner");
        await WaitUntil(() => !HostFiles.IsAlive(setup.DirectoryOf(exiting.Id)), "The second agent did not end");

        using (new RunnerProcess(setup.Options))
        {
            // A que acabou com o runner desligado aparece com o código verdadeiro.
            Assert.Equal(7, (await setup.WaitForSession(exiting.Id, SessionStatus.Ended)).ExitCode);
            await setup.WaitForSession(session.Id, SessionStatus.Running);

            var snapshot = await browser.Open();
            Assert.True(snapshot.Live);
            Assert.Contains("late-Windows_NT", snapshot.Data);
            await browser.Type("echo again-%OS%");
            await browser.Terminal.WaitFor("again-Windows_NT");

            Assert.True(IsRunning(child));
            (await hub.Http.PostAsync($"/api/teams/{setup.TeamId}/sessions/{session.Id}/stop", null)).EnsureSuccessStatusCode();
            await setup.WaitForSession(session.Id, SessionStatus.Ended);
            await WaitUntil(() => !HostFiles.IsAlive(setup.DirectoryOf(session.Id)) && !IsRunning(child), "Stopping left processes behind");
        }
    }

    [Fact]
    public async Task Session_is_interrupted_when_its_host_is_killed()
    {
        await using var hub = await TestHub.Start();
        var setup = await Prepare(hub);
        SessionInfo second;
        using (new RunnerProcess(setup.Options))
        {
            await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
            var first = await setup.StartSession();
            second = await setup.StartSession();
            await using var browser = await setup.OpenBrowser(first.Id);
            var child = await setup.StartChild(browser);
            KillHost(first.Id);
            await setup.WaitForSession(first.Id, SessionStatus.Interrupted);
            await WaitUntil(() => !IsRunning(child), "The agent survived its host");
            await setup.WaitForSession(second.Id, SessionStatus.Running);
        }
        // O mesmo, com o runner desligado.
        KillHost(second.Id);
        using (new RunnerProcess(setup.Options)) await setup.WaitForSession(second.Id, SessionStatus.Interrupted);

        void KillHost(string id)
        {
            using var host = Process.GetProcessById(HostFiles.ReadProcessId(setup.DirectoryOf(id)));
            host.Kill();
            host.WaitForExit();
        }
    }

    [Fact]
    public async Task Program_copy_in_use_is_kept_and_an_old_one_is_removed()
    {
        await using var hub = await TestHub.Start();
        var setup = await Prepare(hub);
        var copies = Path.Combine(setup.Options.ResolvedStateDir, "program");
        var (used, unused) = (Path.Combine(copies, "used"), Path.Combine(copies, "unused"));
        foreach (var copy in new[] { used, unused }) Directory.CreateDirectory(copy);
        var executable = Path.Combine(used, "Orchestrator.Runner.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), executable);
        File.WriteAllText(Path.Combine(used, "library.dll"), "");
        File.WriteAllText(Path.Combine(unused, "Orchestrator.Runner.exe"), "");
        using var running = Process.Start(new ProcessStartInfo(executable, "-n 300 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            var program = new HostProgram(setup.Options, Microsoft.Extensions.Logging.Abstractions.NullLogger<HostProgram>.Instance, TestRunner.ProgramDir);
            Assert.True(File.Exists(program.Executable));
            Assert.False(Directory.Exists(unused));
            Assert.True(File.Exists(Path.Combine(used, "library.dll")));
        }
        finally
        {
            running.Kill();
            running.WaitForExit();
        }
    }
}
