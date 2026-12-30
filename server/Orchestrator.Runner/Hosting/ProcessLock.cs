using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Orchestrator.Runner.Hosting;

/// <summary>
/// Um ficheiro aberto enquanto um processo viver, com o número dele. Se o processo acabar à força, o sistema
/// fecha o ficheiro, por isso não há dúvidas com números de processo reutilizados. Fora de Windows, o
/// ficheiro preso não se pode ler (o número fica noutro, ao lado) e quem pergunta também o prende por um instante.
/// </summary>
public static class ProcessLock
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int TakeAttempts = 20;
    private static readonly TimeSpan PollDelay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(10);

    private static string IdFile(string path) => OperatingSystem.IsWindows() ? path : path + ".pid";

    /// <summary>Falha com IOException se outro processo o tiver.</summary>
    public static FileStream Take(string path)
    {
        var file = Open(path);
        var id = JsonSerializer.SerializeToUtf8Bytes(Environment.ProcessId);
        if (OperatingSystem.IsWindows())
        {
            file.SetLength(0);
            file.Write(id);
            file.Flush();
        }
        else File.WriteAllBytes(IdFile(path), id);
        return file;
    }

    private static FileStream Open(string path)
    {
        if (OperatingSystem.IsWindows()) return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            }
            catch (IOException e) when (attempt < TakeAttempts && e is not (FileNotFoundException or DirectoryNotFoundException))
            {
                // Pode ser só alguém a perguntar.
                Thread.Sleep(PollDelay);
            }
        }
    }

    public static bool IsHeld(string path)
    {
        try
        {
            using var file = OperatingSystem.IsWindows()
                ? new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException e) when (!OperatingSystem.IsWindows() || e.HResult == SharingViolation)
        {
            return true;
        }
    }

    /// <summary>Só faz sentido enquanto o ficheiro estiver preso.</summary>
    public static int ReadProcessId(string path)
    {
        using var file = new FileStream(IdFile(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return JsonSerializer.Deserialize<int>(file);
    }

    /// <summary>Termina o processo que tem o ficheiro, sem tocar nos que ele lançou. False se continuar vivo.</summary>
    /// <param name="kill">Outra forma de o terminar.</param>
    public static async Task<bool> Kill(string path, Action<int>? kill = null)
    {
        if (!IsHeld(path)) return true;
        try
        {
            using var process = Process.GetProcessById(ReadProcessId(path));
            if (!IsHeld(path)) return true;
            if (kill is null) process.Kill();
            else kill(process.Id);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception or IOException or JsonException)
        {
            // Acabou entretanto, ou não há permissão: decide-se pelo ficheiro.
        }
        for (var end = DateTime.UtcNow + KillTimeout; DateTime.UtcNow < end; await Task.Delay(PollDelay))
            if (!IsHeld(path)) return true;
        return false;
    }
}
