using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Orchestrator.Contracts;
using Orchestrator.Runner.Hosting;
using Orchestrator.Runner.Setup;

namespace Orchestrator.Tests;

public sealed class SetupTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("orchestrator-setup-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void Missing_local_data_is_created_and_existing_data_is_kept()
    {
        var root = Path.Combine(_folder, "data");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "agents.json"), "mine");
        var examples = Path.Combine(TestRunner.ProgramDir, "examples");

        Assert.Equal(["settings.json", "global", "projects"], LocalDataSetup.EnsureData(root, examples));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(root, "agents.json")));
        Assert.True(File.Exists(Path.Combine(root, "global", "modes", "detail.md")));
        Assert.Empty(LocalDataSetup.EnsureData(root, examples));
    }

    [Fact]
    public void Saving_the_data_folder_keeps_the_other_settings()
    {
        var file = Path.Combine(_folder, "settings.json");
        File.WriteAllText(file, """{ "Runner": { "SessionHistory": 9, "DataRoot": "old" }, "Logging": {} }""");
        LocalDataSetup.SaveDataRoot(file, @"C:\new");
        var settings = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.Equal((@"C:\new", 9), ((string?)settings["Runner"]!["DataRoot"], (int)settings["Runner"]!["SessionHistory"]!));
        Assert.NotNull(settings["Logging"]);
    }

    [Fact]
    public void Log_file_has_a_size_limit()
    {
        const int limit = 2000;
        var file = Path.Combine(_folder, "runner.log");
        using var log = new FileLog(file, limit);
        for (var i = 0; i < 200; i++) log.Write(LogLevel.Information, "Test", $"line {i}");
        Assert.InRange(Directory.EnumerateFiles(_folder).Sum(f => new FileInfo(f).Length), 1, limit * 2 + 200);
        Assert.Contains("line 199", File.ReadAllText(file));
    }
}

/// <summary>Só corre com um instalador de teste indicado (ver deploy/runner/README.md): instala programas neste PC.</summary>
public sealed class InstallerFactAttribute : FactAttribute
{
    public static string? Installer => Environment.GetEnvironmentVariable("ORCH_TEST_INSTALLER");
    public static string? Update => Environment.GetEnvironmentVariable("ORCH_TEST_INSTALLER_UPDATE");

    public InstallerFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Windows only.";
        else if (Installer is null || Update is null) Skip = "Set ORCH_TEST_INSTALLER and ORCH_TEST_INSTALLER_UPDATE to run it.";
    }
}

public sealed class InstallerTests
{
    private const string TaskName = "Orchestrator Runner Test";

    private static async Task<int> Run(string file, string stateDir, params string[] arguments)
    {
        var start = new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true };
        start.Environment["Runner__StateDir"] = stateDir;
        start.Environment["Runner__TaskName"] = TaskName;
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        return process.ExitCode;
    }

    private static Task<int> Install(string installer, string app, string stateDir, params string[] arguments) =>
        Run(installer, stateDir, ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", $"/DIR={app}", .. arguments]);

    private static async Task<bool> TaskExists() =>
        await Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "", "/query", "/tn", TaskName) == 0;

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        for (var end = DateTime.UtcNow + TimeSpan.FromSeconds(30); DateTime.UtcNow < end; await Task.Delay(50))
            if (condition()) return;
        throw new TimeoutException(what);
    }

    [InstallerFact]
    public async Task Install_update_and_uninstall()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var options = TestRunner.WriteLocalData(hub);
        Directory.Delete(Path.Combine(options.DataRoot, "global"), true);
        var created = await hub.Http.PostAsync("/api/teams/pairing-codes", null);
        var code = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
        var app = Path.Combine(hub.Folder, "installed app");
        var program = Path.Combine(app, "bin", "Orchestrator.Runner.exe");
        var uninstaller = Path.Combine(app, "unins000.exe");
        try
        {
            // Um código errado não deixa nada a arrancar com o Windows.
            Assert.Equal(10, await Install(InstallerFactAttribute.Installer!, app, options.StateDir, $"/DATAROOT={options.DataRoot}", $"/HUB={hub.Url}", "/CODE=WRONG"));
            Assert.False(await TaskExists());

            Assert.Equal(0, await Install(InstallerFactAttribute.Installer!, app, options.StateDir, $"/HUB={hub.Url}", $"/CODE={code}"));
            var team = await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
            Assert.True(await TaskExists());
            Assert.True(File.Exists(Path.Combine(options.DataRoot, "global", "core.md")));

            var response = await hub.Http.PostAsJsonAsync($"/api/teams/{team.Id}/sessions", new StartSessionRequest("demo", SessionKind.Free, "fake", "default"));
            response.EnsureSuccessStatusCode();
            var session = (await response.Content.ReadFromJsonAsync<SessionInfo>())!;
            var directory = Path.Combine(options.SessionsDir, session.Id);
            var host = HostFiles.ReadProcessId(directory);

            // A actualização não pára o agente nem pede nada outra vez.
            var version = FileVersionInfo.GetVersionInfo(program).FileVersion;
            var pairing = File.ReadAllBytes(Path.Combine(options.StateDir, "pairing.bin"));
            Assert.Equal(0, await Install(InstallerFactAttribute.Update!, app, options.StateDir));
            Assert.NotEqual(version, FileVersionInfo.GetVersionInfo(program).FileVersion);
            Assert.Equal(pairing, File.ReadAllBytes(Path.Combine(options.StateDir, "pairing.bin")));
            await WaitUntil(() => ProcessLock.IsHeld(options.LockFile), "The runner did not start after the update");
            await hub.WaitForTeam(t => t.Online && t.Sessions.Any(s => s.Id == session.Id && s.Status == SessionStatus.Running));
            Assert.Equal(host, HostFiles.ReadProcessId(directory));
            Assert.True(HostFiles.IsAlive(directory));

            // Terminar a tarefa pelo Windows também não leva os agentes: estão fora do job dela.
            Assert.Equal(0, await Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "", "/end", "/tn", TaskName));
            await WaitUntil(() => !ProcessLock.IsHeld(options.LockFile), "The task was not ended");
            await Task.Delay(500);
            Assert.True(HostFiles.IsAlive(directory));

            Assert.Equal(0, await Run(uninstaller, options.StateDir, "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"));
            await WaitUntil(() => !Directory.Exists(app), "The program was not removed");
            Assert.False(await TaskExists());
            Assert.False(HostFiles.IsAlive(directory));
            await WaitUntil(() => !Directory.Exists(Path.Combine(options.StateDir, "program")), "The copies of the program were not removed");
            Assert.True(File.Exists(Path.Combine(directory, "session.json")));
            Assert.True(File.Exists(Path.Combine(options.DataRoot, "agents.json")));
        }
        finally
        {
            if (File.Exists(uninstaller))
            {
                await Run(uninstaller, options.StateDir, "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART");
                await WaitUntil(() => !Directory.Exists(app), "The program was not removed");
            }
        }
    }
}

/// <summary>Só corre com dois pacotes indicados (ver deploy/runner/README.md): instala programas nesta máquina.</summary>
public sealed class InstallScriptFactAttribute : FactAttribute
{
    public InstallScriptFactAttribute()
    {
        if (OperatingSystem.IsWindows()) Skip = "Linux and macOS only.";
        else if (InstallerFactAttribute.Installer is null || InstallerFactAttribute.Update is null) Skip = "Set ORCH_TEST_INSTALLER and ORCH_TEST_INSTALLER_UPDATE to run it.";
    }
}

public sealed class InstallScriptTests
{
    private static async Task<(int Code, string Output)> Run(string script, string home, string stateDir, params string[] arguments)
    {
        var start = new ProcessStartInfo("bash", [script, .. arguments]) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["ORCHESTRATOR_RUNNER_DIR"] = home;
        start.Environment["Runner__StateDir"] = stateDir;
        start.Environment["Runner__TaskName"] = "Orchestrator Runner Test";
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var (output, error) = (process.StandardOutput.ReadToEndAsync(timeout.Token), process.StandardError.ReadToEndAsync(timeout.Token));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await output + await error);
    }

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        for (var end = DateTime.UtcNow + TimeSpan.FromSeconds(60); DateTime.UtcNow < end; await Task.Delay(50))
            if (condition()) return;
        throw new TimeoutException(what);
    }

    [InstallScriptFact]
    public async Task Install_update_and_uninstall()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var options = TestRunner.WriteLocalData(hub);
        Directory.Delete(Path.Combine(options.DataRoot, "global"), true);
        var created = await hub.Http.PostAsync("/api/teams/pairing-codes", null);
        var code = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
        var (first, second) = (InstallerFactAttribute.Installer!, InstallerFactAttribute.Update!);
        var program = Path.Combine(hub.Folder, "installed app");
        Task<(int Code, string Output)> Script(string script, params string[] arguments) => Run(script, program, options.StateDir, arguments);
        async Task Ok(Task<(int Code, string Output)> run)
        {
            var (exit, output) = await run;
            Assert.True(exit == 0, output);
        }
        try
        {
            // Um código errado não deixa nada a arrancar.
            Assert.Equal(10, (await Script(first, "--data-dir", options.DataRoot, "--hub", hub.Url, "--code", "WRONG")).Code);
            Assert.False(ProcessLock.IsHeld(options.LockFile));

            await Ok(Script(first, "--hub", hub.Url, "--code", code));
            var team = await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
            Assert.Equal(OperatingSystem.IsMacOS() ? "macOS" : "Linux", team.System);
            Assert.True(File.Exists(Path.Combine(options.DataRoot, "global", "core.md")));

            var response = await hub.Http.PostAsJsonAsync($"/api/teams/{team.Id}/sessions", new StartSessionRequest("demo", SessionKind.Free, "fake", "default"));
            response.EnsureSuccessStatusCode();
            var session = (await response.Content.ReadFromJsonAsync<SessionInfo>())!;
            var directory = Path.Combine(options.SessionsDir, session.Id);
            var host = HostFiles.ReadProcessId(directory);
            var pairing = File.ReadAllBytes(Path.Combine(options.StateDir, "pairing.bin"));

            // Se o runner cair, o sistema volta a lançá-lo; o agente continua.
            using (var runner = Process.GetProcessById(ProcessLock.ReadProcessId(options.LockFile))) runner.Kill();
            await WaitUntil(() => !ProcessLock.IsHeld(options.LockFile), "The runner was not killed");
            await WaitUntil(() => ProcessLock.IsHeld(options.LockFile), "The runner was not started again");
            Assert.True(HostFiles.IsAlive(directory));

            // A actualização não pára o agente nem pede nada outra vez.
            var before = File.GetLastWriteTimeUtc(Path.Combine(program, "bin", "Orchestrator.Runner.dll"));
            await Ok(Script(second));
            Assert.NotEqual(before, File.GetLastWriteTimeUtc(Path.Combine(program, "bin", "Orchestrator.Runner.dll")));
            Assert.Equal(pairing, File.ReadAllBytes(Path.Combine(options.StateDir, "pairing.bin")));
            await WaitUntil(() => ProcessLock.IsHeld(options.LockFile), "The runner did not start after the update");
            await hub.WaitForTeam(t => t.Online && t.Sessions.Any(s => s.Id == session.Id && s.Status == SessionStatus.Running));
            Assert.Equal(host, HostFiles.ReadProcessId(directory));
            Assert.True(HostFiles.IsAlive(directory));

            await Ok(Script(second, "uninstall"));
            Assert.False(Directory.Exists(program));
            Assert.False(HostFiles.IsAlive(directory));
            Assert.False(ProcessLock.IsHeld(options.LockFile));
            Assert.False(Directory.Exists(Path.Combine(options.StateDir, "program")));
            Assert.True(File.Exists(Path.Combine(directory, "session.json")));
            Assert.True(File.Exists(Path.Combine(options.DataRoot, "agents.json")));
        }
        finally
        {
            if (Directory.Exists(program)) await Script(second, "uninstall");
        }
    }
}

/// <summary>O que se escreve para o systemd e o launchd, com caminhos que precisam de aspas.</summary>
public sealed class UnixAutostartTests
{
    private const string Program = "/home/me/my $app/50%/Orchestrator.Runner";

    [Fact]
    public void Systemd_unit_keeps_the_agents_and_escapes_the_paths()
    {
        var lines = LinuxAutostart.BuildUnit(new Orchestrator.Runner.RunnerOptions(), Program, "/usr/bin:/home/me/.local/bin").Split('\n');
        Assert.Contains("""ExecStart="/home/me/my $$app/50%%/Orchestrator.Runner" """.TrimEnd(), lines);
        Assert.Contains("""Environment="PATH=/usr/bin:/home/me/.local/bin" """.TrimEnd(), lines);
        Assert.Contains("KillMode=process", lines);
        Assert.Contains("WantedBy=default.target", lines);
    }

    [Fact]
    public void Launchd_agent_keeps_the_agents_and_a_separate_state_folder()
    {
        var options = new Orchestrator.Runner.RunnerOptions { StateDir = Path.GetFullPath("state & more") };
        var dict = MacAutostart.BuildAgent(options, Program, "/usr/bin").Root!.Element("dict")!;
        string Value(string key) => dict.Elements("key").Single(k => k.Value == key).ElementsAfterSelf().First().ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
        Assert.Equal("<string>orchestrator-runner</string>", Value("Label"));
        Assert.Equal("<true />", Value("AbandonProcessGroup"));
        Assert.Contains($"<string>{Program}</string><string>--Runner:StateDir=", Value("ProgramArguments"));
        Assert.Contains("state &amp; more</string>", Value("ProgramArguments"));
        Assert.Equal("<dict><key>PATH</key><string>/usr/bin</string></dict>", Value("EnvironmentVariables"));
    }

    /// <summary>A ligação ao Hub fora de Windows só tem as permissões do ficheiro a protegê-la.</summary>
    [Fact]
    public void Pairing_can_only_be_read_by_its_owner()
    {
        var folder = Directory.CreateTempSubdirectory("orchestrator-pairing-").FullName;
        try
        {
            var options = new Orchestrator.Runner.RunnerOptions { StateDir = Path.Combine(folder, "state") };
            var store = new Orchestrator.Runner.PairingStore(options);
            foreach (var token in new[] { "first", "second" })
            {
                store.Save(new Orchestrator.Runner.Pairing("https://hub", "1", token));
                Assert.Equal(token, store.Load()!.Token);
            }
            if (OperatingSystem.IsWindows()) return;
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(options.StateDir, "pairing.bin")));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(options.StateDir));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
