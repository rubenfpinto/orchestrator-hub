using System.Collections;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Orchestrator.Runner.Terminal;

/// <summary>
/// Processo ligado a um pseudo-terminal de Linux ou macOS. Se o host da sessão acabar à força, o terminal fecha e o
/// sistema avisa o agente (SIGHUP), que por omissão o termina.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class UnixTerminal : IPseudoTerminal
{
    /// <summary>
    /// Abrir o terminal já na sessão nova torna-o o terminal dela, e é isso que faz o Ctrl+C chegar ao agente. Passa pela
    /// shell porque, em macOS, o posix_spawn abre os ficheiros antes de criar a sessão.
    /// </summary>
    private const string OpenTerminal = "exec \"$@\" <>\"$0\" >&0 2>&0";
    private const int ReadWrite = 2;
    private const short CanRead = 1, CanWrite = 4;
    private const int PollMilliseconds = 50;
    private const int WriteBlock = 256;
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    private readonly int _pid;
    private readonly int _master;
    /// <summary>Fica aberto para a última saída não se perder quando o agente fecha o dele (macOS).</summary>
    private readonly int _slave;
    private readonly Lock _lock = new();
    private volatile bool _exited;
    private bool _closed;

    private UnixTerminal(int pid, int master, int slave) => (_pid, _master, _slave) = (pid, master, slave);

    private static int NoControllingTerminal => OperatingSystem.IsMacOS() ? 0x20000 : 0x100;

    public static UnixTerminal Start(IReadOnlyList<string> arguments, string workingDirectory, int columns, int rows)
    {
        UnixProcess.AdoptOrphans();
        var master = CheckFile(posix_openpt(ReadWrite | NoControllingTerminal));
        var slave = -1;
        try
        {
            CheckFile(grantpt(master));
            CheckFile(unlockpt(master));
            var name = Marshal.PtrToStringUTF8(ptsname(master)) ?? throw new Win32Exception();
            slave = CheckFile(open(name, ReadWrite | NoControllingTerminal));
            SetSize(master, columns, rows);
            var pid = UnixProcess.Spawn([UnixProcess.Shell, "-c", OpenTerminal, name, .. arguments], workingDirectory, TerminalEnvironment(), master, slave);
            return new UnixTerminal(pid, master, slave);
        }
        catch
        {
            if (slave >= 0) close(slave);
            close(master);
            throw;
        }
    }

    /// <summary>O runner arrancado pelo sistema não tem terminal nem, em alguns sistemas, a língua definida.</summary>
    private static Dictionary<string, string> TerminalEnvironment()
    {
        var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string?)e.Value ?? "");
        environment["TERM"] = "xterm-256color";
        environment["COLORTERM"] = "truecolor";
        if (!new[] { "LC_ALL", "LC_CTYPE", "LANG" }.Any(name => environment.GetValueOrDefault(name) is { Length: > 0 }))
            environment["LANG"] = OperatingSystem.IsMacOS() ? "en_US.UTF-8" : "C.UTF-8";
        return environment;
    }

    public async Task<int> Run(Action<string> onOutput)
    {
        var reader = Task.Factory.StartNew(() => ReadOutput(onOutput), TaskCreationOptions.LongRunning);
        // Com a adopção de órfãos, também é preciso recolher os que acabam.
        var code = await Task.Factory.StartNew(() => UnixProcess.Wait(_pid, reapOthers: OperatingSystem.IsLinux()), TaskCreationOptions.LongRunning);
        // O que o agente deixou a correr acaba com ele, como em Windows; senão a leitura podia não ter fim.
        Kill();
        _exited = true;
        await reader;
        return code;
    }

    private unsafe void ReadOutput(Action<string> onOutput)
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[16 * 1024];
        var chars = new char[bytes.Length + 1];
        while (true)
        {
            // Ordem: primeiro ver se acabou e só depois se ainda há texto, para não perder o último.
            var ending = _exited;
            var ready = Wait(CanRead, PollMilliseconds);
            if (ready == 0 && ending) return;
            if (ready <= 0) continue;
            nint count;
            fixed (byte* buffer = bytes) count = read(_master, buffer, bytes.Length);
            if (count <= 0)
            {
                if (ending) return;
                Thread.Sleep(PollMilliseconds);
                continue;
            }
            var length = decoder.GetChars(bytes, 0, (int)count, chars, 0);
            if (length > 0) onOutput(new string(chars, 0, length));
        }
    }

    private unsafe int Wait(short events, int milliseconds)
    {
        var file = new PollFile { File = _master, Events = events };
        return poll(&file, 1, milliseconds);
    }

    public unsafe void Write(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        lock (_lock)
        {
            var end = DateTime.UtcNow + WriteTimeout;
            // Se o agente não estiver a ler, o terminal enche: desiste-se em vez de prender o host.
            for (var offset = 0; offset < bytes.Length && !_closed && !_exited && DateTime.UtcNow < end;)
            {
                if (Wait(CanWrite, PollMilliseconds) <= 0) continue;
                fixed (byte* buffer = bytes)
                {
                    // Aos poucos: um bloco maior do que o espaço livre ficava à espera.
                    var count = write(_master, buffer + offset, Math.Min(bytes.Length - offset, WriteBlock));
                    if (count > 0) offset += (int)count;
                }
            }
        }
    }

    public void Resize(int columns, int rows)
    {
        lock (_lock)
            if (!_closed) SetSize(_master, columns, rows);
    }

    /// <summary>O host só tem os processos do agente: em Linux inclui os órfãos que adoptou.</summary>
    public void Kill() => UnixProcess.KillTree(Environment.ProcessId, includeRoot: false);

    public void Dispose()
    {
        if (!_exited) Kill();
        lock (_lock)
        {
            if (_closed) return;
            _closed = true;
            close(_slave);
            close(_master);
        }
    }

    private static unsafe void SetSize(int file, int columns, int rows)
    {
        var size = new WindowSize { Rows = (ushort)rows, Columns = (ushort)columns };
        // O ioctl tem argumentos variáveis. Em ARM, a Apple passa-os pela pilha: os zeros ocupam os registos até lá.
        if (!OperatingSystem.IsMacOS()) ioctl(file, 0x5414, &size);
        else if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) ioctl(file, 0x80087467, 0, 0, 0, 0, 0, 0, &size);
        else ioctl(file, 0x80087467, &size);
    }

    private static int CheckFile(int result) => result >= 0 ? result : throw new Win32Exception(Marshal.GetLastPInvokeError());

    // ---------------------------------------------------------------- libc

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowSize
    {
        public ushort Rows, Columns, Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFile
    {
        public int File;
        public short Events, Returned;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int posix_openpt(int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int grantpt(int file);

    [DllImport("libc", SetLastError = true)]
    private static extern int unlockpt(int file);

    [DllImport("libc")]
    private static extern nint ptsname(int file);

    [DllImport("libc", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc")]
    private static extern int close(int file);

    [DllImport("libc")]
    private static extern unsafe nint read(int file, byte* buffer, nint count);

    [DllImport("libc")]
    private static extern unsafe nint write(int file, byte* buffer, nint count);

    [DllImport("libc")]
    private static extern unsafe int poll(PollFile* files, uint count, int timeout);

    [DllImport("libc")]
    private static extern unsafe int ioctl(int file, nuint request, void* argument);

    [DllImport("libc")]
    private static extern unsafe int ioctl(int file, nuint request, nint a, nint b, nint c, nint d, nint e, nint f, void* argument);
}
