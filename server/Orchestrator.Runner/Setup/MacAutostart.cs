using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace Orchestrator.Runner.Setup;

/// <summary>Agente do launchd, na sessão gráfica do utilizador: é onde o Keychain com os logins está aberto.</summary>
public static class MacAutostart
{
    private const string Label = "launchd";
    private const int StartAttempts = 20;
    private static readonly TimeSpan StartDelay = TimeSpan.FromMilliseconds(500);

    [DllImport("libc")]
    private static extern uint getuid();

    private static string Domain => $"gui/{getuid()}";

    private static string AgentFile(RunnerOptions options) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", Autostart.UnitName(options) + ".plist");

    public static async Task<string?> Enable(RunnerOptions options)
    {
        var file = AgentFile(options);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await Unload(options);
        BuildAgent(options, Autostart.UnixExecutable, Autostart.SearchPath).Save(file);
        // O launchd pode ainda estar a parar o anterior.
        for (var attempt = 1; ; attempt++)
        {
            var error = await Autostart.Run(Label, "launchctl", "bootstrap", Domain, file);
            if (error is null || attempt == StartAttempts) return error;
            await Task.Delay(StartDelay);
        }
    }

    public static async Task<string?> Remove(RunnerOptions options)
    {
        await Unload(options);
        File.Delete(AgentFile(options));
        return null;
    }

    /// <summary>Dá erro se não estiver carregado, que é o caso normal na primeira vez.</summary>
    private static Task<string?> Unload(RunnerOptions options) => Autostart.Run(Label, "launchctl", "bootout", $"{Domain}/{Autostart.UnitName(options)}");

    public static XDocument BuildAgent(RunnerOptions options, string executable, string path)
    {
        static XElement[] Entry(string key, XElement value) => [new("key", key), value];
        static XElement Text(string value) => new("string", value);
        return new XDocument(
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict",
                Entry("Label", Text(Autostart.UnitName(options))),
                Entry("ProgramArguments", new XElement("array", Autostart.Command(options, executable).Select(Text))),
                Entry("EnvironmentVariables", new XElement("dict", Entry("PATH", Text(path)))),
                Entry("RunAtLoad", new XElement("true")),
                Entry("KeepAlive", new XElement("true")),
                Entry("ThrottleInterval", new XElement("integer", Autostart.RestartSeconds)),
                // Os agentes continuam a trabalhar quando o runner pára.
                Entry("AbandonProcessGroup", new XElement("true")))));
    }
}
