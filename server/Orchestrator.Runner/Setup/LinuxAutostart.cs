namespace Orchestrator.Runner.Setup;

/// <summary>
/// Unidade do systemd do utilizador. Arranca no login; num Linux sem ecrã, arranca com a máquina se o utilizador tiver
/// "linger" (ver deploy/runner/install.sh).
/// </summary>
public static class LinuxAutostart
{
    private const string Label = "systemd";

    private static string Unit(RunnerOptions options) => Autostart.UnitName(options) + ".service";

    private static string UnitFile(RunnerOptions options) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "systemd", "user", Unit(options));

    public static async Task<string?> Enable(RunnerOptions options)
    {
        var file = UnitFile(options);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, BuildUnit(options, Autostart.UnixExecutable, Autostart.SearchPath));
        return await Control("daemon-reload") ?? await Control("enable", Unit(options)) ?? await Control("restart", Unit(options));
    }

    public static async Task<string?> Remove(RunnerOptions options)
    {
        var file = UnitFile(options);
        if (!File.Exists(file)) return null;
        if (await Control("disable", "--now", Unit(options)) is { } error) return error;
        File.Delete(file);
        return await Control("daemon-reload");
    }

    public static string BuildUnit(RunnerOptions options, string executable, string path) => $"""
        [Unit]
        Description={options.TaskName}
        StartLimitIntervalSec=0

        [Service]
        ExecStart={string.Join(' ', Autostart.Command(options, executable).Select(a => Quote(a).Replace("$", "$$")))}
        Environment={Quote("PATH=" + path)}
        Restart=always
        RestartSec={Autostart.RestartSeconds}
        # The agents keep running when the runner stops or restarts.
        KillMode=process

        [Install]
        WantedBy=default.target

        """.ReplaceLineEndings("\n");

    private static string Quote(string value) => $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%")}\"";

    private static Task<string?> Control(params string[] arguments) => Autostart.Run(Label, "systemctl", ["--user", .. arguments]);
}
