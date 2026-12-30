using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Orchestrator.Runner.Terminal;

/// <summary>
/// Processos em Linux e macOS. O Process do .NET não cria sessões, e o fork não é seguro num programa com várias
/// threads: usa-se o posix_spawn.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static unsafe class UnixProcess
{
    public const string Shell = "/bin/sh";
    private const int Interrupted = 4;
    private const int KillSignal = 9;
    private const short SetSignalDefaults = 0x04, SetSignalMask = 0x08;
    /// <summary>Folga para os tipos posix_spawn*_t e sigset_t, cujo tamanho muda com o sistema.</summary>
    private const int NativeStructSize = 1024;
    private const int KillRounds = 40;
    private static readonly TimeSpan KillRoundDelay = TimeSpan.FromMilliseconds(15);

    private static short NewSession => (short)(OperatingSystem.IsMacOS() ? 0x400 : 0x80);

    /// <summary>Lança um processo numa sessão nova, com os sinais como de origem (o .NET ignora o SIGPIPE, e isso herda-se).</summary>
    public static int Spawn(IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment, params ReadOnlySpan<int> closeInChild)
    {
        // chdir: uma pasta que não exista dava um erro difícil de perceber.
        if (!Directory.Exists(workingDirectory)) throw new DirectoryNotFoundException(workingDirectory);
        var attributes = NativeMemory.AllocZeroed(NativeStructSize);
        var actions = NativeMemory.AllocZeroed(NativeStructSize);
        var signals = NativeMemory.AllocZeroed(NativeStructSize);
        var argv = ToNative(arguments);
        var envp = ToNative(environment.Select(e => $"{e.Key}={e.Value}").ToList());
        try
        {
            Check(posix_spawnattr_init(attributes));
            Check(posix_spawn_file_actions_init(actions));
            try
            {
                sigemptyset(signals);
                Check(posix_spawnattr_setsigmask(attributes, signals));
                sigfillset(signals);
                Check(posix_spawnattr_setsigdefault(attributes, signals));
                Check(posix_spawnattr_setflags(attributes, (short)(NewSession | SetSignalDefaults | SetSignalMask)));
                Check(posix_spawn_file_actions_addchdir_np(actions, workingDirectory));
                foreach (var file in closeInChild) Check(posix_spawn_file_actions_addclose(actions, file));
                Check(posix_spawn(out var pid, arguments[0], actions, attributes, argv, envp));
                return pid;
            }
            finally
            {
                posix_spawn_file_actions_destroy(actions);
                posix_spawnattr_destroy(attributes);
            }
        }
        finally
        {
            Free(argv);
            Free(envp);
            NativeMemory.Free(signals);
            NativeMemory.Free(actions);
            NativeMemory.Free(attributes);
        }
    }

    /// <summary>Espera por um filho e devolve o código de saída; o de um processo morto por um sinal é 128 mais o sinal, como na shell.</summary>
    /// <param name="reapOthers">Recolhe também outros filhos que acabem entretanto. Só num processo que não use a classe Process.</param>
    public static int Wait(int pid, bool reapOthers = false)
    {
        while (true)
        {
            var ended = waitpid(reapOthers ? -1 : pid, out var status, 0);
            if (ended < 0 && Marshal.GetLastPInvokeError() != Interrupted) throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (ended != pid) continue;
            var signal = status & 0x7f;
            return signal == 0 ? (status >> 8) & 0xff : 128 + signal;
        }
    }

    /// <summary>Em Linux, os processos que percam o pai passam a ser filhos deste, e o KillTree continua a vê-los.</summary>
    public static void AdoptOrphans()
    {
        const int setChildSubreaper = 36;
        if (OperatingSystem.IsLinux()) prctl(setChildSubreaper, 1, 0, 0, 0);
    }

    /// <summary>
    /// Termina os descendentes de um processo e tudo o que esteja nas sessões deles. Repete até não sobrar nenhum, porque
    /// podem estar a criar outros. Um processo que tenha saído da árvore de propósito (daemon) pode escapar em macOS.
    /// </summary>
    public static void KillTree(int root, bool includeRoot)
    {
        var family = new HashSet<int> { root };
        for (var round = 0; round < KillRounds; round++)
        {
            var running = Running();
            while (running.Count(p => (family.Contains(p.Parent) || family.Contains(p.Session)) && family.Add(p.Id)) > 0) { }
            var targets = running.Where(p => family.Contains(p.Id) && p.Id != Environment.ProcessId && (includeRoot || p.Id != root)).ToList();
            if (targets.Count == 0) return;
            foreach (var process in targets.OrderByDescending(p => p.Id == root)) kill(process.Id, KillSignal);
            Thread.Sleep(KillRoundDelay);
        }
    }

    private static List<(int Id, int Parent, int Session)> Running() => OperatingSystem.IsMacOS() ? RunningOnMac() : RunningOnLinux();

    private static List<(int, int, int)> RunningOnLinux()
    {
        var result = new List<(int, int, int)>();
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), out var pid)) continue;
            try
            {
                // "pid (nome) estado pai grupo sessão ...": o nome pode ter espaços e parênteses.
                var stat = File.ReadAllText(Path.Combine(directory, "stat"));
                var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                if (fields[0] is not ("Z" or "X")) result.Add((pid, int.Parse(fields[1]), int.Parse(fields[3])));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Acabou entretanto.
            }
        }
        return result;
    }

    private static List<(int, int, int)> RunningOnMac()
    {
        const int basicInfo = 3, infoSize = 136, zombie = 5;
        var pids = new int[Math.Max(proc_listallpids(null, 0), 0) + 256];
        fixed (int* buffer = pids) proc_listallpids(buffer, pids.Length * sizeof(int));
        var result = new List<(int, int, int)>();
        var info = stackalloc int[infoSize / sizeof(int)];
        foreach (var pid in pids.Where(p => p > 0).Distinct())
        {
            // struct proc_bsdinfo: flags, status, xstatus, pid, ppid, ...
            if (proc_pidinfo(pid, basicInfo, 0, info, infoSize) == infoSize && info[1] != zombie) result.Add((pid, info[4], getsid(pid)));
        }
        return result;
    }

    public static void Check(int error)
    {
        if (error != 0) throw new Win32Exception(error);
    }

    private static byte** ToNative(IReadOnlyList<string> values)
    {
        var list = (byte**)NativeMemory.AllocZeroed((nuint)(values.Count + 1), (nuint)sizeof(byte*));
        for (var i = 0; i < values.Count; i++) list[i] = (byte*)Marshal.StringToCoTaskMemUTF8(values[i]);
        return list;
    }

    private static void Free(byte** list)
    {
        for (var item = list; *item != null; item++) Marshal.FreeCoTaskMem((nint)(*item));
        NativeMemory.Free(list);
    }

    // ---------------------------------------------------------------- libc

    [DllImport("libc")]
    private static extern int posix_spawn(out int pid, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, void* actions, void* attributes, byte** argv, byte** envp);

    [DllImport("libc")]
    private static extern int posix_spawnattr_init(void* attributes);

    [DllImport("libc")]
    private static extern int posix_spawnattr_destroy(void* attributes);

    [DllImport("libc")]
    private static extern int posix_spawnattr_setflags(void* attributes, short flags);

    [DllImport("libc")]
    private static extern int posix_spawnattr_setsigmask(void* attributes, void* signals);

    [DllImport("libc")]
    private static extern int posix_spawnattr_setsigdefault(void* attributes, void* signals);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_init(void* actions);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_destroy(void* actions);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_addclose(void* actions, int file);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_addchdir_np(void* actions, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [DllImport("libc")]
    private static extern int sigemptyset(void* signals);

    [DllImport("libc")]
    private static extern int sigfillset(void* signals);

    [DllImport("libc", SetLastError = true)]
    private static extern int waitpid(int pid, out int status, int options);

    [DllImport("libc")]
    private static extern int kill(int pid, int signal);

    [DllImport("libc")]
    private static extern int getsid(int pid);

    [DllImport("libc")]
    private static extern int prctl(int option, nint a, nint b, nint c, nint d);

    [DllImport("libproc")]
    private static extern int proc_listallpids(int* buffer, int size);

    [DllImport("libproc")]
    private static extern int proc_pidinfo(int pid, int flavor, ulong argument, void* buffer, int size);
}
