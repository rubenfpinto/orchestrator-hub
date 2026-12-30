using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Orchestrator.Runner.Terminal;

namespace Orchestrator.Runner.Hosting;

/// <summary>
/// Lança um processo que não depende deste: consola própria (fechar a do runner não o afecta), sem herdar
/// handles e fora do job object do runner, se houver um. O Process.Start não permite escolher isto.
/// </summary>
public static class DetachedProcess
{
    private const uint UnicodeEnvironment = 0x400, BreakawayFromJob = 0x1000000, NoWindow = 0x8000000;
    private const int AccessDenied = 5;

    /// <summary>A shell acaba logo e o processo fica sem pai: ninguém tem de o recolher quando acabar.</summary>
    private const string LaunchAndLeave = "\"$0\" \"$@\" </dev/null >/dev/null 2>&1 &";

    public static void Start(IReadOnlyList<string> command, string workingDirectory, IReadOnlyDictionary<string, string> environment)
    {
        if (OperatingSystem.IsWindows()) StartOnWindows(CommandLine.Join(command), workingDirectory, environment);
        else UnixProcess.Wait(UnixProcess.Spawn([UnixProcess.Shell, "-c", LaunchAndLeave, .. command], workingDirectory, environment));
    }

    [SupportedOSPlatform("windows")]
    private static unsafe void StartOnWindows(string commandLine, string workingDirectory, IReadOnlyDictionary<string, string> environment)
    {
        var startup = new StartupInfo { Size = sizeof(StartupInfo) };
        ProcessInformation info;
        fixed (char* env = EnvironmentBlock(environment))
        {
            if (!Create(commandLine, BreakawayFromJob, env, workingDirectory, ref startup, out info))
            {
                // O job de quem lançou o runner pode não deixar sair; então o host só vive enquanto esse job viver.
                if (Marshal.GetLastPInvokeError() != AccessDenied || !Create(commandLine, 0, env, workingDirectory, ref startup, out info))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
        new SafeProcessHandle(info.Process, true).Dispose();
        new SafeFileHandle(info.Thread, true).Dispose();
    }

    private static unsafe bool Create(string commandLine, uint flags, char* environment, string workingDirectory, ref StartupInfo startup, out ProcessInformation info)
    {
        // O CreateProcess pode escrever na linha de comandos: vai uma cópia.
        fixed (char* line = (commandLine + '\0').ToCharArray())
            return CreateProcess(null, line, 0, 0, false, flags | NoWindow | UnicodeEnvironment, environment, workingDirectory, ref startup, out info);
    }

    private static string EnvironmentBlock(IReadOnlyDictionary<string, string> environment)
    {
        var block = new StringBuilder();
        foreach (var (key, value) in environment.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)) block.Append(key).Append('=').Append(value).Append('\0');
        return block.Append('\0').ToString();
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
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern unsafe bool CreateProcess(string? application, char* commandLine, nint processAttributes, nint threadAttributes, bool inheritHandles,
        uint flags, char* environment, string workingDirectory, ref StartupInfo startup, out ProcessInformation information);
}
