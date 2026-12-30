using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orchestrator.Runner.Terminal;

namespace Orchestrator.Runner.Hosting;

/// <summary>O que o host tem de lançar: CommandLine em Windows, Arguments nos outros sistemas. O ambiente não fica em disco: o host já arranca com o do agente.</summary>
public sealed record HostLaunch(string CommandLine, string WorkingDirectory, int Columns, int Rows, IReadOnlyList<string>? Arguments = null);

/// <summary>Como a sessão acabou. Error é só o tipo do erro, porque vai para o Hub; Detail fica no PC.</summary>
public sealed record HostExit(int? ExitCode, DateTimeOffset EndedAt, string? Error = null, string? Detail = null);

/// <summary>Ficheiros que o host e o runner partilham na pasta da sessão.</summary>
public static class HostFiles
{
    private static string LaunchFile(string directory) => Path.Combine(directory, "host.json");
    private static string LockFile(string directory) => Path.Combine(directory, "host.lock");
    private static string ExitFile(string directory) => Path.Combine(directory, "exit.json");

    /// <summary>O macOS não aceita caminhos de sockets muito maiores do que isto.</summary>
    private const int MaxSocketPath = 100;

    /// <summary>
    /// Fora de Windows, um pipe é um socket num ficheiro. O nome vai completo porque a pasta temporária, onde o .NET o
    /// punha, pode mudar entre um runner e o seguinte.
    /// </summary>
    public static string PipeName(string directory)
    {
        directory = Path.TrimEndingDirectorySeparator(directory);
        if (OperatingSystem.IsWindows()) return $"orchestrator-{Path.GetFileName(directory)}";
        var socket = Path.Combine(directory, "host.sock");
        return Encoding.UTF8.GetByteCount(socket) <= MaxSocketPath ? socket
            : $"/tmp/orchestrator-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(directory)))[..16]}.sock";
    }

    public static void WriteLaunch(string directory, HostLaunch launch) => File.WriteAllText(LaunchFile(directory), JsonSerializer.Serialize(launch));

    public static HostLaunch ReadLaunch(string directory) => JsonSerializer.Deserialize<HostLaunch>(File.ReadAllText(LaunchFile(directory)))!;

    /// <summary>Preso enquanto o host viver.</summary>
    public static FileStream Lock(string directory) => ProcessLock.Take(LockFile(directory));

    public static bool IsAlive(string directory) => ProcessLock.IsHeld(LockFile(directory));

    public static int ReadProcessId(string directory) => ProcessLock.ReadProcessId(LockFile(directory));

    /// <summary>Termina o host à força, com o agente. Em Windows é o job object que o leva.</summary>
    public static Task<bool> Kill(string directory) => OperatingSystem.IsWindows() ? ProcessLock.Kill(LockFile(directory)) : ProcessLock.Kill(LockFile(directory), KillFamily);

    [UnsupportedOSPlatform("windows")]
    private static void KillFamily(int host) => UnixProcess.KillTree(host, includeRoot: true);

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
