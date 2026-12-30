using System.Diagnostics;
using System.Runtime.Versioning;

namespace Orchestrator.Tests;

/// <summary>A shell que faz de agente (cmd.exe ou bash), com os mesmos comandos em cada sistema.</summary>
public static class TestShell
{
    private static bool Windows => OperatingSystem.IsWindows();

    /// <summary>
    /// Fora de Windows é um script que salta as opções de verdade postas antes do "-c": o bash não as aceitava.
    /// </summary>
    public static string Command { get; } = OperatingSystem.IsWindows() ? "cmd" : WriteAgent();

    [UnsupportedOSPlatform("windows")]
    private static string WriteAgent()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "fake-agent");
        var temporary = $"{file}.{Environment.ProcessId}";
        File.WriteAllText(temporary, "#!/bin/bash\nwhile [ $# -gt 0 ] && [ \"$1\" != -c ]; do shift; done\nexec bash \"$@\"\n");
        File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.Move(temporary, file, true);
        return file;
    }

    /// <summary>Escreve o nome da variável se ela não existir, como o cmd, e fica à espera de comandos.</summary>
    public static string[] Start(string text, string? missingVariable = null, string? variable = null)
    {
        if (Windows) return ["/k", $"echo {text}{(missingVariable is null ? "" : $"-%{missingVariable}%")}{(variable is null ? "" : $"-%{variable}%")}"];
        var shown = text + (missingVariable is null ? "" : $"-${{{missingVariable}:-%{missingVariable}%}}") + (variable is null ? "" : $"-${variable}");
        // O Esc apaga a linha, como no cmd: é o que se envia para interromper o agente. O Bash 3.2 do macOS serve.
        return ["-c", $"stty kill '^['; echo \"{shown}\"; exec bash --noprofile --norc --noediting -i"];
    }

    /// <summary>Mostra um ficheiro da pasta de uma variável.</summary>
    public static string[] Show(string variable, string file) => Windows ? ["/c", "type", $@"%{variable}%\{file}"] : ["-c", $"cat \"${variable}/{file}\""];

    public static string[] Show(string file) => Windows ? ["/c", "type", file] : ["-c", $"cat {file}"];

    /// <summary>Um texto que só fica igual ao Result se a shell o executar: o que se escreve também aparece no terminal.</summary>
    public static string Echo(string name) => $"echo {Typed(name)}";
    public static string Typed(string name) => Windows ? $"{name}-%OS%" : $"{name}-$((6*7))";
    public static string Result(string name) => Windows ? $"{name}-Windows_NT" : $"{name}-42";

    public static string WaitThen(int seconds, string command) => Windows ? $"ping -n {seconds + 1} 127.0.0.1 >nul & {command}" : $"sleep {seconds}; {command}";

    public static string SumAndAccents => Windows ? "set /a 40+2 & echo olá" : "echo -n $((40+2)); echo olá";

    /// <summary>Um caminho escrito como em Windows, na forma deste sistema.</summary>
    public static string Local(string path) => Windows ? path : path.Replace("C:", "").Replace('\\', '/');
}

/// <summary>Um processo lançado pelo agente em segundo plano.</summary>
public sealed class ChildProcess
{
    private readonly string _name = $"orch{Guid.NewGuid():N}"[..16];
    private readonly string _file;

    /// <summary>O que se escreve no agente para o lançar.</summary>
    public string Command { get; }

    /// <param name="ownSession">Numa sessão própria, como o Claude Code faz em Linux e macOS com os comandos que corre.</param>
    public ChildProcess(string folder, bool ownSession)
    {
        if (OperatingSystem.IsWindows())
        {
            // Um nome que mais ninguém tem.
            _file = Path.Combine(folder, _name + ".exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), _file);
            Command = $"start /b \"\" \"{_file}\" -n 300 127.0.0.1 >nul";
            return;
        }
        _file = Path.Combine(folder, _name);
        var script = $"sh -c 'echo $$ > {_file}.tmp; mv {_file}.tmp {_file}; exec sleep 300'";
        // O macOS não tem o comando setsid.
        Command = (ownSession && OperatingSystem.IsLinux() ? "setsid " : "") + script + " &";
    }

    public bool IsRunning
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return File.Exists(_file) && Processes(int.Parse(File.ReadAllText(_file)));
            var processes = Process.GetProcessesByName(_name);
            foreach (var process in processes) process.Dispose();
            return processes.Length > 0;
        }
    }

    private static bool Processes(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
