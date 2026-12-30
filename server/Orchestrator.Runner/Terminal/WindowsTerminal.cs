using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Orchestrator.Runner.Terminal;

/// <summary>
/// Processo ligado a um pseudo-terminal do Windows (ConPTY). O processo e os filhos ficam num job object:
/// se o host da sessão acabar, o Windows termina-os, e não ficam agentes perdidos a gastar tokens.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsTerminal : IPseudoTerminal
{
    private readonly FileStream _input;
    private readonly FileStream _output;
    private readonly SafeFileHandle _job;
    private readonly SafeProcessHandle _process;
    private readonly Lock _lock = new();
    private nint _console;

    private WindowsTerminal(nint console, SafeProcessHandle process, SafeFileHandle job, SafeFileHandle input, SafeFileHandle output)
    {
        (_console, _process, _job) = (console, process, job);
        _input = new FileStream(input, FileAccess.Write, 0);
        _output = new FileStream(output, FileAccess.Read, 0);
    }

    /// <summary>O processo recebe o ambiente deste.</summary>
    public static unsafe WindowsTerminal Start(string commandLine, string workingDirectory, int columns, int rows)
    {
        // Quem lançou o runner pode ter mandado ignorar o Ctrl+C, e isso herda-se: o agente não se podia interromper.
        SetConsoleCtrlHandler(0, false);
        Check(CreatePipe(out var consoleInput, out var input, 0, 0));
        Check(CreatePipe(out var output, out var consoleOutput, 0, 0));
        nint console;
        using (consoleInput)
        using (consoleOutput)
            Marshal.ThrowExceptionForHR(CreatePseudoConsole(new Coord((short)columns, (short)rows), consoleInput, consoleOutput, 0, out console));

        var job = CreateKillOnCloseJob();
        nint attributes = 0;
        try
        {
            nint size = 0;
            InitializeProcThreadAttributeList(0, 1, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            Check(InitializeProcThreadAttributeList(attributes, 1, 0, ref size));
            Check(UpdateProcThreadAttribute(attributes, 0, AttributePseudoConsole, console, nint.Size, 0, 0));

            var startup = new StartupInfoEx { AttributeList = attributes };
            startup.StartupInfo.Size = sizeof(StartupInfoEx);
            // Com os handles a zero, o processo usa o pseudo-terminal mesmo que o host tenha a saída redireccionada.
            startup.StartupInfo.Flags = StartfUseStdHandles;

            ProcessInformation info;
            fixed (char* line = commandLine + '\0')
            {
                // Arranca suspenso para entrar no job antes de poder criar filhos.
                Check(CreateProcess(null, line, 0, 0, false, CreateSuspended | ExtendedStartupInfo, null, workingDirectory, ref startup, out info));
            }
            var process = new SafeProcessHandle(info.Process, true);
            using var thread = new SafeFileHandle(info.Thread, true);
            if (!AssignProcessToJobObject(job, process))
            {
                var error = Marshal.GetLastPInvokeError();
                TerminateProcess(process, 1);
                process.Dispose();
                throw new Win32Exception(error);
            }
            ResumeThread(thread);
            return new WindowsTerminal(console, process, job, input, output);
        }
        catch
        {
            ClosePseudoConsole(console);
            job.Dispose();
            input.Dispose();
            output.Dispose();
            throw;
        }
        finally
        {
            if (attributes != 0)
            {
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }
        }
    }

    public async Task<int> Run(Action<string> onOutput)
    {
        var reader = Task.Factory.StartNew(() => ReadOutput(onOutput), TaskCreationOptions.LongRunning);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handle = new ProcessWaitHandle(_process);
        var registration = ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => exited.TrySetResult(), null, Timeout.Infinite, true);
        await exited.Task;
        registration.Unregister(null);
        GetExitCodeProcess(_process, out var code);
        // Fechar a consola é o que faz a leitura chegar ao fim.
        CloseConsole();
        await reader;
        return code;
    }

    private void ReadOutput(Action<string> onOutput)
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[16 * 1024];
        var chars = new char[bytes.Length + 1];
        try
        {
            while (_output.Read(bytes) is > 0 and var read)
            {
                var count = decoder.GetChars(bytes, 0, read, chars, 0);
                if (count > 0) onOutput(new string(chars, 0, count));
            }
        }
        catch (IOException)
        {
            // O outro lado fechou.
        }
    }

    public void Write(string text)
    {
        try
        {
            lock (_lock)
            {
                _input.Write(Encoding.UTF8.GetBytes(text));
                _input.Flush();
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // O processo acabou entretanto.
        }
    }

    public void Resize(int columns, int rows)
    {
        lock (_lock)
            if (_console != 0) ResizePseudoConsole(_console, new Coord((short)columns, (short)rows));
    }

    public void Kill() => TerminateJobObject(_job, 1);

    private void CloseConsole()
    {
        nint console;
        lock (_lock) (console, _console) = (_console, 0);
        if (console != 0) ClosePseudoConsole(console);
    }

    public void Dispose()
    {
        if (!_job.IsClosed) Kill();
        CloseConsole();
        _input.Dispose();
        _output.Dispose();
        _process.Dispose();
        _job.Dispose();
    }

    private static unsafe SafeFileHandle CreateKillOnCloseJob()
    {
        var job = CreateJobObject(0, null);
        if (job.IsInvalid) throw new Win32Exception();
        var limits = new JobExtendedLimits { LimitFlags = JobLimitKillOnClose };
        Check(SetInformationJobObject(job, JobExtendedLimitInformation, ref limits, sizeof(JobExtendedLimits)));
        return job;
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(SafeProcessHandle process) => SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), false);
    }

    // ---------------------------------------------------------------- Win32

    private const nint AttributePseudoConsole = 0x00020016;
    private const int StartfUseStdHandles = 0x100;
    private const uint CreateSuspended = 0x4, ExtendedStartupInfo = 0x80000;
    private const int JobExtendedLimitInformation = 9;
    private const uint JobLimitKillOnClose = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Coord(short x, short y)
    {
        public readonly short X = x, Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2Size;
        public nint Reserved2, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobExtendedLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadTransfer, WriteTransfer, OtherTransfer;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32")]
    private static extern bool SetConsoleCtrlHandler(nint handler, bool add);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, nint attributes, int size);

    [DllImport("kernel32")]
    private static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out nint console);

    [DllImport("kernel32")]
    private static extern int ResizePseudoConsole(nint console, Coord size);

    [DllImport("kernel32")]
    private static extern void ClosePseudoConsole(nint console);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, nint value, nint size, nint previous, nint returnSize);

    [DllImport("kernel32")]
    private static extern void DeleteProcThreadAttributeList(nint list);

    [DllImport("kernel32", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern unsafe bool CreateProcess(string? application, char* commandLine, nint processAttributes, nint threadAttributes, bool inheritHandles,
        uint flags, char* environment, string workingDirectory, ref StartupInfoEx startup, out ProcessInformation information);

    [DllImport("kernel32")]
    private static extern uint ResumeThread(SafeFileHandle thread);

    [DllImport("kernel32")]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int code);

    [DllImport("kernel32")]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint code);

    [DllImport("kernel32", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(nint attributes, string? name);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref JobExtendedLimits limits, int size);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [DllImport("kernel32")]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint code);
}
