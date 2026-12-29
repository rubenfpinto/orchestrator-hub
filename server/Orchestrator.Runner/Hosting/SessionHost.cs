using System.IO.Pipes;
using Orchestrator.Runner.Sessions;
using Orchestrator.Runner.Terminal;

namespace Orchestrator.Runner.Hosting;

/// <summary>
/// O processo "Orchestrator.Runner host {pasta}": tem o terminal de uma sessão e sobrevive ao runner.
/// O runner liga-se por um pipe a que só a conta Windows actual tem acesso.
/// </summary>
public sealed class SessionHost(string directory)
{
    public const string Command = "host";
    /// <summary>O agente só arranca com um runner ligado; se ele morreu entretanto, ninguém ia saber deste processo.</summary>
    private static readonly TimeSpan FirstConnectionTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PipeRetryDelay = TimeSpan.FromMilliseconds(100);

    private volatile HostPipe? _pipe;

    public async Task<int> Run()
    {
        using var alive = HostFiles.Lock(directory);
        NamedPipeServerStream first;
        using (var timeout = new CancellationTokenSource(FirstConnectionTimeout))
        {
            try
            {
                first = await Accept(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                return 1;
            }
        }

        HostExit exit;
        using var stopping = new CancellationTokenSource();
        try
        {
            var launch = HostFiles.ReadLaunch(directory);
            var terminal = PseudoTerminal.Start(launch.CommandLine, launch.WorkingDirectory, launch.Columns, launch.Rows);
            using var live = new LiveTerminal(terminal, directory, (seq, text) => _pipe?.Send(new(HostMessageType.Output, text, seq)));
            _ = Serve(first, live, stopping.Token);
            exit = new HostExit(await live.Run(), DateTimeOffset.UtcNow);
        }
        catch (Exception e)
        {
            exit = new HostExit(null, DateTimeOffset.UtcNow, e.GetType().Name, e.Message);
        }

        // O ficheiro vem antes de fechar o pipe: é ao perder a ligação que o runner o procura.
        HostFiles.WriteExit(directory, exit);
        stopping.Cancel();
        if (_pipe is { } pipe) await pipe.Finish();
        else first.Dispose();
        return 0;
    }

    private async Task Serve(NamedPipeServerStream stream, LiveTerminal live, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var pipe = new HostPipe(stream);
                _pipe = pipe;
                pipe.Send(new(HostMessageType.Started));
                await pipe.Run(message => Handle(message, pipe, live));
                live.Detach();
                stream = await Accept(ct);
            }
        }
        catch (OperationCanceledException)
        {
            // A sessão acabou.
        }
    }

    private async Task<NamedPipeServerStream> Accept(CancellationToken ct)
    {
        while (true)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(HostFiles.PipeName(directory), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
                await server.WaitForConnectionAsync(ct);
                return server;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A ligação anterior ainda não fechou do outro lado.
                server?.Dispose();
                await Task.Delay(PipeRetryDelay, ct);
            }
            catch
            {
                server?.Dispose();
                throw;
            }
        }
    }

    private static void Handle(HostMessage message, HostPipe pipe, LiveTerminal live)
    {
        switch (message.Type)
        {
            case HostMessageType.Attach:
                var (text, seq) = live.Attach();
                pipe.Send(new(HostMessageType.Snapshot, text, seq));
                break;
            case HostMessageType.Detach:
                live.Detach();
                break;
            case HostMessageType.Input when message.Text is { } input:
                live.Write(input);
                break;
            case HostMessageType.Resize:
                live.Resize(message.Columns, message.Rows);
                break;
            case HostMessageType.Kill:
                live.Kill();
                break;
        }
    }
}
