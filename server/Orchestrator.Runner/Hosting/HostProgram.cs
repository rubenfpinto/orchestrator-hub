using System.Security.Cryptography;
using System.Text;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner.Hosting;

/// <summary>
/// Cópia do programa de onde correm os hosts e os hooks. Sem ela, um agente a trabalhar prendia os ficheiros
/// do runner e não deixava actualizá-lo.
/// </summary>
public sealed class HostProgram(RunnerOptions options, ILogger<HostProgram> log, string? programDir = null)
{
    public static readonly string ExecutableName = "Orchestrator.Runner" + (OperatingSystem.IsWindows() ? ".exe" : "");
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
            .Where(f => !f.FullName.StartsWith(state, PathRules.Comparison))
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

    /// <summary>Um host prende a cópia de onde corre enquanto viver.</summary>
    public static FileStream Use(string directory) => new(Path.Combine(directory, ExecutableName), FileMode.Open, FileAccess.Read, FileShare.Read);

    private void RemoveOthers(string current)
    {
        if (!Directory.Exists(CopiesDir)) return;
        foreach (var directory in Directory.EnumerateDirectories(CopiesDir).Where(d => d != current))
        {
            try
            {
                // Primeiro o executável: o Windows recusa apagá-lo se algum host correr dali, e a cópia fica inteira.
                // Os outros sistemas deixam apagar: aí pergunta-se se algum host a tem presa (Use).
                var executable = Path.Combine(directory, ExecutableName);
                if (OperatingSystem.IsWindows()) File.Delete(executable);
                using (OperatingSystem.IsWindows() || !File.Exists(executable) ? null : new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.None))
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
        DetachedProcess.Start([executable, SessionHost.Command, sessionDirectory], Path.GetDirectoryName(executable)!, environment);
    }
}
