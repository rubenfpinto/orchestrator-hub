using System.ComponentModel;
using System.Diagnostics;
using Orchestrator.Runner.Hosting;

namespace Orchestrator.Runner.Setup;

/// <summary>
/// Mantém o runner a correr na sessão do utilizador, sem administrador. Não é um serviço do sistema: um serviço não vê
/// os logins dos agentes.
/// </summary>
public static class Autostart
{
    /// <summary>De quanto em quanto tempo se relança um runner que parou, em Linux e macOS.</summary>
    public const int RestartSeconds = 10;

    /// <summary>Fica a arrancar no login e arranca já. Devolve o erro, se houver.</summary>
    public static Task<string?> Enable(RunnerOptions options) =>
        OperatingSystem.IsWindows() ? WindowsAutostart.Enable(options)
        : OperatingSystem.IsMacOS() ? MacAutostart.Enable(options)
        : LinuxAutostart.Enable(options);

    /// <summary>Deixa de arrancar e pára o runner. Os agentes continuam a trabalhar.</summary>
    public static async Task<string?> Disable(RunnerOptions options)
    {
        var error = OperatingSystem.IsWindows() ? await WindowsAutostart.Remove(options)
            : OperatingSystem.IsMacOS() ? await MacAutostart.Remove(options)
            : await LinuxAutostart.Remove(options);
        return error ?? (await ProcessLock.Kill(options.LockFile) ? null : "The runner could not be stopped.");
    }

    /// <summary>O programa e os argumentos. Uma pasta de estado própria tem de ir: é lá que estão as outras definições.</summary>
    internal static List<string> Command(RunnerOptions options, string executable) => options.StateDir.Length == 0
        ? [executable]
        : [executable, $"--{RunnerOptions.Section}:{nameof(RunnerOptions.StateDir)}={options.ResolvedStateDir}"];

    internal static string UnixExecutable => Path.Combine(AppContext.BaseDirectory, HostProgram.ExecutableName);

    /// <summary>O sistema não lê o perfil da shell: guarda-se o PATH de quem instala, que é onde os agentes estão.</summary>
    internal static string SearchPath => Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";

    /// <summary>O nome em minúsculas e com hífenes, para nomes de ficheiros.</summary>
    internal static string UnitName(RunnerOptions options) => options.TaskName.ToLowerInvariant().Replace(' ', '-');

    /// <summary>Null se correu bem; senão o que o programa escreveu.</summary>
    internal static async Task<string?> Run(string label, string file, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(file, arguments)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            })!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await output;
            return process.ExitCode == 0 ? null : $"{label}: {(await error).Trim()}";
        }
        catch (Win32Exception e)
        {
            return $"{label}: {e.Message}";
        }
    }
}
