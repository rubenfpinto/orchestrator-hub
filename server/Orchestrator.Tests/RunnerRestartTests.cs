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

    private static Task WaitUntil(Func<bool> condition, string what) => WaitUntil(() => Task.FromResult(condition()), what);

    private static async Task WaitUntil(Func<Task<bool>> condition, string what)
    {
        for (var end = DateTime.UtcNow + Timeout; DateTime.UtcNow < end; await Task.Delay(50))
            if (await condition()) return;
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

        public Task Press(string keys) => connection.InvokeAsync(nameof(AppHub.SendInput), teamId, sessionId, keys);

        public Task Resize(int columns, int rows) => connection.InvokeAsync(nameof(AppHub.ResizeTerminal), teamId, sessionId, columns, rows);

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

        public async Task<ChildProcess> StartChild(Browser browser, bool ownSession)
        {
            var child = new ChildProcess(Hub.Folder, ownSession);
            await browser.Type(child.Command);
            await WaitUntil(() => child.IsRunning, "The child process did not start");
            return child;
        }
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
        ChildProcess child;
        Browser browser;
        using (new RunnerProcess(setup.Options))
        {
            await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
            session = await setup.StartSession();
            exiting = await setup.StartSession();
            browser = await setup.OpenBrowser(session.Id);
            // Largo, para o que se escreve caber numa linha mesmo com uma pasta temporária de nome comprido.
            await browser.Resize(400, 30);
            child = await setup.StartChild(browser, ownSession: true);
            await browser.Type(TestShell.WaitThen(3, TestShell.Echo("late")));
            await browser.Terminal.WaitFor(TestShell.Typed("late"));
            await using var other = await setup.OpenBrowser(exiting.Id);
            await other.Resize(400, 30);
            await other.Type(TestShell.WaitThen(2, "exit 7"));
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
        Assert.DoesNotContain(TestShell.Result("late"), Log());
        await hub.WaitForTeam(t => !t.Online);
        await WaitUntil(() => Log().Contains(TestShell.Result("late")), "The agent stopped with the runner");
        await WaitUntil(() => !HostFiles.IsAlive(setup.DirectoryOf(exiting.Id)), "The second agent did not end");

        using (new RunnerProcess(setup.Options))
        {
            // A que acabou com o runner desligado aparece com o código verdadeiro.
            Assert.Equal(7, (await setup.WaitForSession(exiting.Id, SessionStatus.Ended)).ExitCode);
            await setup.WaitForSession(session.Id, SessionStatus.Running);

            var snapshot = await browser.Open();
            Assert.True(snapshot.Live);
            Assert.Contains(TestShell.Result("late"), snapshot.Data);
            await browser.Type(TestShell.Echo("again"));
            await browser.Terminal.WaitFor(TestShell.Result("again"));

            Assert.True(child.IsRunning);
            (await hub.Http.PostAsync($"/api/teams/{setup.TeamId}/sessions/{session.Id}/stop", null)).EnsureSuccessStatusCode();
            await setup.WaitForSession(session.Id, SessionStatus.Ended);
            await WaitUntil(() => !HostFiles.IsAlive(setup.DirectoryOf(session.Id)) && !child.IsRunning, "Stopping left processes behind");
        }
    }

    /// <summary>O Ctrl+C só chega ao programa se o terminal for mesmo o da sessão do agente.</summary>
    [Fact]
    public async Task Interrupt_and_size_reach_the_program_in_the_terminal()
    {
        await using var hub = await TestHub.Start();
        var setup = await Prepare(hub);
        using var runner = new RunnerProcess(setup.Options);
        await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        var session = await setup.StartSession();
        await using var browser = await setup.OpenBrowser(session.Id);
        await browser.Type(OperatingSystem.IsWindows() ? "ping -n 300 127.0.0.1 >nul" : "sleep 300");
        // Num PC ocupado o programa pode ainda não ter arrancado quando o Ctrl+C chega: insiste.
        await WaitUntil(async () =>
        {
            await Task.Delay(1000);
            await browser.Press("\x03");
            await Task.Delay(200);
            await browser.Type(TestShell.Echo("free"));
            await Task.Delay(500);
            return browser.Terminal.Shows(TestShell.Result("free"));
        }, "Ctrl+C did not interrupt the program");

        await browser.Resize(97, 31);
        await Task.Delay(500);
        await browser.Type(OperatingSystem.IsWindows() ? "mode con" : "stty size");
        await browser.Terminal.WaitFor(OperatingSystem.IsWindows() ? "97" : "31 97");
        (await hub.Http.PostAsync($"/api/teams/{setup.TeamId}/sessions/{session.Id}/stop", null)).EnsureSuccessStatusCode();
        await setup.WaitForSession(session.Id, SessionStatus.Ended);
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
            var child = await setup.StartChild(browser, ownSession: false);
            KillHost(first.Id);
            await setup.WaitForSession(first.Id, SessionStatus.Interrupted);
            await WaitUntil(() => !child.IsRunning, "The agent survived its host");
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
        var executable = Path.Combine(used, HostProgram.ExecutableName);
        // Em Windows, o que protege a cópia é haver um programa a correr dela; nos outros sistemas, o host prende-a.
        if (OperatingSystem.IsWindows()) File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), executable);
        else File.WriteAllText(executable, "");
        File.WriteAllText(Path.Combine(used, "library.dll"), "");
        File.WriteAllText(Path.Combine(unused, HostProgram.ExecutableName), "");
        using var held = OperatingSystem.IsWindows() ? null : HostProgram.Use(used);
        using var running = OperatingSystem.IsWindows() ? Process.Start(new ProcessStartInfo(executable, "-n 300 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }) : null;
        try
        {
            var program = new HostProgram(setup.Options, Microsoft.Extensions.Logging.Abstractions.NullLogger<HostProgram>.Instance, TestRunner.ProgramDir);
            Assert.True(File.Exists(program.Executable));
            Assert.False(Directory.Exists(unused));
            Assert.True(File.Exists(Path.Combine(used, "library.dll")));
        }
        finally
        {
            running?.Kill();
            running?.WaitForExit();
        }
    }
}
