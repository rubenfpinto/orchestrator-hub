using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Orchestrator.Runner.Hosting;
using Orchestrator.Runner.Terminal;

namespace Orchestrator.Runner.Setup;

/// <summary>
/// Tarefa agendada que mantém o runner a correr na sessão do utilizador. Não é um serviço do Windows:
/// um serviço não vê os logins dos agentes. Não precisa de administrador.
/// </summary>
public static class Autostart
{
    /// <summary>O mesmo programa sem janela de consola, criado pelo deploy/runner/build.ps1.</summary>
    private const string BackgroundExecutable = "Orchestrator.Runner.Background.exe";
    private const string ConsoleExecutable = "Orchestrator.Runner.exe";
    /// <summary>De quanto em quanto tempo o Windows confirma que o runner está vivo e o relança se não estiver.</summary>
    private const string CheckInterval = "PT5M";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>Cria a tarefa e arranca já o runner por ela. Devolve o erro, se houver.</summary>
    public static async Task<string?> Enable(RunnerOptions options)
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, BuildTask(options, WindowsIdentity.GetCurrent().Name).ToString(), Encoding.Unicode);
            return await TaskScheduler("/create", "/tn", options.TaskName, "/xml", file, "/f") ?? await TaskScheduler("/run", "/tn", options.TaskName);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>Apaga a tarefa e pára o runner. Os agentes continuam a trabalhar.</summary>
    public static async Task<string?> Disable(RunnerOptions options)
    {
        if (await TaskScheduler("/query", "/tn", options.TaskName) is null && await TaskScheduler("/delete", "/tn", options.TaskName, "/f") is { } error) return error;
        return await ProcessLock.Kill(options.LockFile) ? null : "The runner could not be stopped.";
    }

    public static XElement BuildTask(RunnerOptions options, string user)
    {
        var background = Path.Combine(AppContext.BaseDirectory, BackgroundExecutable);
        var executable = File.Exists(background) ? background : Path.Combine(AppContext.BaseDirectory, ConsoleExecutable);
        // Uma pasta de estado própria tem de ir na tarefa: é lá que estão as outras definições.
        var arguments = options.StateDir.Length == 0 ? null : new XElement(Ns + "Arguments", CommandLine.Join([$"--{RunnerOptions.Section}:{nameof(RunnerOptions.StateDir)}={options.ResolvedStateDir}"]));
        return new XElement(Ns + "Task", new XAttribute("version", "1.2"),
            new XElement(Ns + "Triggers",
                new XElement(Ns + "LogonTrigger", new XElement(Ns + "UserId", user)),
                new XElement(Ns + "TimeTrigger",
                    new XElement(Ns + "Repetition", new XElement(Ns + "Interval", CheckInterval)),
                    new XElement(Ns + "StartBoundary", "2020-01-01T00:00:00"))),
            new XElement(Ns + "Principals",
                new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                    new XElement(Ns + "UserId", user),
                    new XElement(Ns + "LogonType", "InteractiveToken"),
                    new XElement(Ns + "RunLevel", "LeastPrivilege"))),
            new XElement(Ns + "Settings",
                new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(Ns + "DisallowStartIfOnBatteries", false),
                new XElement(Ns + "StopIfGoingOnBatteries", false),
                new XElement(Ns + "ExecutionTimeLimit", "PT0S")),
            new XElement(Ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(Ns + "Exec", new XElement(Ns + "Command", executable), arguments)));
    }

    /// <summary>Null se correu bem; senão o que o schtasks escreveu.</summary>
    private static async Task<string?> TaskScheduler(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await output;
        return process.ExitCode == 0 ? null : $"Task Scheduler: {(await error).Trim()}";
    }
}
