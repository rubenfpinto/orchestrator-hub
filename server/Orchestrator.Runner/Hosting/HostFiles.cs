using System.Text.Json;

namespace Orchestrator.Runner.Hosting;

/// <summary>O que o host tem de lançar. O ambiente não fica em disco: o host já arranca com o do agente.</summary>
public sealed record HostLaunch(string CommandLine, string WorkingDirectory, int Columns, int Rows);

/// <summary>Como a sessão acabou. Error é só o tipo do erro, porque vai para o Hub; Detail fica no PC.</summary>
public sealed record HostExit(int? ExitCode, DateTimeOffset EndedAt, string? Error = null, string? Detail = null);

/// <summary>Ficheiros que o host e o runner partilham na pasta da sessão.</summary>
public static class HostFiles
{
    private static string LaunchFile(string directory) => Path.Combine(directory, "host.json");
    private static string LockFile(string directory) => Path.Combine(directory, "host.lock");
    private static string ExitFile(string directory) => Path.Combine(directory, "exit.json");

    public static string PipeName(string directory) => $"orchestrator-{Path.GetFileName(Path.TrimEndingDirectorySeparator(directory))}";

    public static void WriteLaunch(string directory, HostLaunch launch) => File.WriteAllText(LaunchFile(directory), JsonSerializer.Serialize(launch));

    public static HostLaunch ReadLaunch(string directory) => JsonSerializer.Deserialize<HostLaunch>(File.ReadAllText(LaunchFile(directory)))!;

    /// <summary>Preso enquanto o host viver.</summary>
    public static FileStream Lock(string directory) => ProcessLock.Take(LockFile(directory));

    public static bool IsAlive(string directory) => ProcessLock.IsHeld(LockFile(directory));

    public static int ReadProcessId(string directory) => ProcessLock.ReadProcessId(LockFile(directory));

    /// <summary>Termina o host à força; o job object leva o agente.</summary>
    public static Task<bool> Kill(string directory) => ProcessLock.Kill(LockFile(directory));

    public static void WriteExit(string directory, HostExit exit) => WriteWhole(ExitFile(directory), JsonSerializer.Serialize(exit));

    /// <summary>Null se o host ainda corre ou se acabou à força.</summary>
    public static HostExit? ReadExit(string directory)
    {
        var file = ExitFile(directory);
        return File.Exists(file) ? JsonSerializer.Deserialize<HostExit>(File.ReadAllText(file)) : null;
    }

    /// <summary>Escreve ao lado e troca, para nunca haver um ficheiro a meio.</summary>
    public static void WriteWhole(string file, string text)
    {
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, file, true);
    }
}
