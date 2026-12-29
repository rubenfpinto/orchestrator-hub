using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Orchestrator.Runner.Hosting;

/// <summary>
/// Um ficheiro aberto enquanto um processo viver, com o número dele. Se o processo acabar à força, o Windows
/// fecha o ficheiro, por isso não há dúvidas com números de processo reutilizados.
/// </summary>
public static class ProcessLock
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private static readonly TimeSpan PollDelay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Falha com IOException se outro processo o tiver.</summary>
    public static FileStream Take(string path)
    {
        var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        file.SetLength(0);
        file.Write(JsonSerializer.SerializeToUtf8Bytes(Environment.ProcessId));
        file.Flush();
        return file;
    }

    public static bool IsHeld(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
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

    /// <summary>Só faz sentido enquanto o ficheiro estiver preso.</summary>
    public static int ReadProcessId(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return JsonSerializer.Deserialize<int>(file);
    }

    /// <summary>Termina o processo que tem o ficheiro, sem tocar nos que ele lançou. False se continuar vivo.</summary>
    public static async Task<bool> Kill(string path)
    {
        if (!IsHeld(path)) return true;
        try
        {
            using var process = Process.GetProcessById(ReadProcessId(path));
            if (IsHeld(path)) process.Kill();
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
