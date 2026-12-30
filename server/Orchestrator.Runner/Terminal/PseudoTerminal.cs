using Orchestrator.Runner.Hosting;

namespace Orchestrator.Runner.Terminal;

/// <summary>Um agente ligado a um pseudo-terminal. Cada sistema tem o seu.</summary>
public interface IPseudoTerminal : IDisposable
{
    /// <summary>Lê a saída até ao fim, entregando texto completo (sem partir caracteres), e devolve o código de saída.</summary>
    Task<int> Run(Action<string> onOutput);
    void Write(string text);
    void Resize(int columns, int rows);
    /// <summary>Termina o agente e tudo o que ele lançou.</summary>
    void Kill();
}

public static class PseudoTerminal
{
    /// <summary>O processo recebe o ambiente deste.</summary>
    public static IPseudoTerminal Start(HostLaunch launch) => OperatingSystem.IsWindows()
        ? WindowsTerminal.Start(launch.CommandLine, launch.WorkingDirectory, launch.Columns, launch.Rows)
        : UnixTerminal.Start(launch.Arguments ?? throw new InvalidOperationException("The launch has no arguments."), launch.WorkingDirectory, launch.Columns, launch.Rows);
}
