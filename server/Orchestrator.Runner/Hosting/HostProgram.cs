using System.Security.Cryptography;
using System.Text;
using Orchestrator.Runner.Terminal;

namespace Orchestrator.Runner.Hosting;

/// <summary>
/// Cópia do programa de onde correm os hosts e os hooks. Sem ela, um agente a trabalhar prendia os ficheiros
/// do runner e não deixava actualizá-lo.
/// </summary>
public sealed class HostProgram(RunnerOptions options, ILogger<HostProgram> log, string? programDir = null)
{
    private const string ExecutableName = "Orchestrator.Runner.exe";
    private readonly string _source = programDir ?? AppContext.BaseDirectory;
    private readonly Lock _lock = new();
    private string? _executable;

    private string CopiesDir => Path.Combine(options.ResolvedStateDir, "program");

    /// <summary>Executável da cópia desta versão; cria-a na primeira vez.</summary>
    public string Executable
    {
        get
        {
            lock (_lock) return _executable ??= Path.Combine(Copy(), ExecutableName);
        }
    }

    private string Copy()
    {
        var state = options.ResolvedStateDir + Path.DirectorySeparatorChar;
        var files = new DirectoryInfo(_source).EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(f => !f.FullName.StartsWith(state, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.FullName, StringComparer.Ordinal).ToList();
        var listing = string.Join('\n', files.Select(f => $"{Path.GetRelativePath(_source, f.FullName)}|{f.Length}|{f.LastWriteTimeUtc.Ticks}"));
        var target = Path.Combine(CopiesDir, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(listing)))[..12]);
        RemoveOthers(target);
        if (Directory.Exists(target)) return target;

        // Copia ao lado e muda o nome no fim: uma cópia a meio nunca é usada.
        var temporary = target + ".tmp";
        foreach (var file in files)
        {
            var destination = Path.Combine(temporary, Path.GetRelativePath(_source, file.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            file.CopyTo(destination, true);
        }
        Directory.Move(temporary, target);
        return target;
    }

    private void RemoveOthers(string current)
    {
        if (!Directory.Exists(CopiesDir)) return;
        foreach (var directory in Directory.EnumerateDirectories(CopiesDir).Where(d => d != current))
        {
            try
            {
                // Primeiro o executável: o Windows recusa apagá-lo se algum host correr dali, e a cópia fica inteira.
                File.Delete(Path.Combine(directory, ExecutableName));
                Directory.Delete(directory, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.LogDebug("Program copy {Folder} is still in use", Path.GetFileName(directory));
            }
        }
    }

    /// <summary>Lança o host de uma sessão com o ambiente do agente.</summary>
    public void Start(string sessionDirectory, IReadOnlyDictionary<string, string> environment)
    {
        var executable = Executable;
        DetachedProcess.Start(CommandLine.Join([executable, SessionHost.Command, sessionDirectory]), Path.GetDirectoryName(executable)!, environment);
    }
}
