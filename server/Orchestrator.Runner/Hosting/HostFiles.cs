using System.Text.Json;

namespace Orchestrator.Runner.Hosting;

/// <summary>O que o host tem de lançar. O ambiente não fica em disco: o host já arranca com o do agente.</summary>
public sealed record HostLaunch(string CommandLine, string WorkingDirectory, int Columns, int Rows);

/// <summary>Como a sessão acabou. Error é só o tipo do erro, porque vai para o Hub; Detail fica no PC.</summary>
public sealed record HostExit(int? ExitCode, DateTimeOffset EndedAt, string? Error = null, string? Detail = null);

/// <summary>Ficheiros que o host e o runner partilham na pasta da sessão.</summary>
public static class HostFiles
{
    private const int SharingViolation = unchecked((int)0x80070020);

    private static string LaunchFile(string directory) => Path.Combine(directory, "host.json");
    private static string LockFile(string directory) => Path.Combine(directory, "host.lock");
    private static string ExitFile(string directory) => Path.Combine(directory, "exit.json");

    public static string PipeName(string directory) => $"orchestrator-{Path.GetFileName(Path.TrimEndingDirectorySeparator(directory))}";

    public static void WriteLaunch(string directory, HostLaunch launch) => File.WriteAllText(LaunchFile(directory), JsonSerializer.Serialize(launch));

    public static HostLaunch ReadLaunch(string directory) => JsonSerializer.Deserialize<HostLaunch>(File.ReadAllText(LaunchFile(directory)))!;

    /// <summary>
    /// Aberto enquanto o host viver. Se ele acabar à força, o Windows fecha o ficheiro, por isso não há dúvidas
    /// com números de processo reutilizados.
    /// </summary>
    public static FileStream Lock(string directory)
    {
        var file = new FileStream(LockFile(directory), FileMode.Create, FileAccess.Write, FileShare.Read);
        file.Write(JsonSerializer.SerializeToUtf8Bytes(Environment.ProcessId));
        file.Flush();
        return file;
    }

    public static bool IsAlive(string directory)
    {
        try
        {
            using var file = new FileStream(LockFile(directory), FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException e) when (e.HResult == SharingViolation)
        {
            return true;
        }
    }

    /// <summary>Só faz sentido enquanto o host estiver vivo.</summary>
    public static int ReadProcessId(string directory)
    {
        using var file = new FileStream(LockFile(directory), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return JsonSerializer.Deserialize<int>(file);
    }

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
