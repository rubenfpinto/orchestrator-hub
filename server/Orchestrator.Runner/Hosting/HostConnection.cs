using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using Orchestrator.Contracts;

namespace Orchestrator.Runner.Hosting;

/// <summary>O lado do runner: segue um host até ele acabar e volta a ligar-se se o pipe cair.</summary>
public sealed class HostConnection(string directory, Action<long, string> onOutput) : IDisposable
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ReconnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PollDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan SnapshotTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _stopping = new();
    private readonly Queue<TaskCompletionSource<TerminalSnapshot?>> _snapshots = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile HostPipe? _pipe;
    private volatile bool _attached;

    /// <summary>Completa quando a sessão acabar. Null se o host acabou sem dizer como.</summary>
    public Task<HostExit?> Ended { get; private set; } = Task.FromResult<HostExit?>(null);

    /// <summary>Espera que o host acabado de lançar tenha o agente a correr. Falha com o erro do host.</summary>
    public async Task Start()
    {
        var first = await Connect(StartTimeout) ?? throw new TimeoutException("The session host did not answer.");
        Ended = Follow(first);
        await Task.WhenAny(Ended, _started.Task);
        if (_started.Task.IsCompleted) return;
        var exit = await Ended;
        throw new InvalidOperationException($"The agent could not be started: {exit?.Detail ?? "the session host ended"}");
    }

    /// <summary>Volta a seguir um host lançado por outro runner.</summary>
    public void Resume() => Ended = Follow(null);

    private async Task<HostExit?> Follow(NamedPipeClientStream? stream)
    {
        while (true)
        {
            if (stream is not null)
            {
                using var pipe = new HostPipe(stream);
                _pipe = pipe;
                // O Dispose pode ter corrido antes de haver pipe para fechar.
                if (_stopping.IsCancellationRequested) pipe.Dispose();
                if (_attached) _ = RequestSnapshot(pipe);
                await pipe.Run(Handle);
                _pipe = null;
                lock (_snapshots)
                    while (_snapshots.TryDequeue(out var pending)) pending.TrySetResult(null);
            }
            _stopping.Token.ThrowIfCancellationRequested();
            // Primeiro o host e depois o ficheiro: se ele acabar entre as duas perguntas, o ficheiro já lá está.
            var alive = HostFiles.IsAlive(directory);
            var exit = HostFiles.ReadExit(directory);
            if (exit is not null || !alive) return exit;
            await Task.Delay(PollDelay, _stopping.Token);
            stream = await Connect(ReconnectTimeout);
        }
    }

    private async Task<NamedPipeClientStream?> Connect(TimeSpan timeout)
    {
        var stream = new NamedPipeClientStream(".", HostFiles.PipeName(directory), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await stream.ConnectAsync(timeout, _stopping.Token);
            return stream;
        }
        catch (Exception e)
        {
            stream.Dispose();
            if (e is TimeoutException or IOException) return null;
            throw;
        }
    }

    private void Handle(HostMessage message)
    {
        switch (message.Type)
        {
            case HostMessageType.Started:
                _started.TrySetResult();
                break;
            case HostMessageType.Snapshot:
                TaskCompletionSource<TerminalSnapshot?>? pending;
                lock (_snapshots) _snapshots.TryDequeue(out pending);
                pending?.TrySetResult(new TerminalSnapshot(message.Text ?? "", message.Seq, true));
                break;
            case HostMessageType.Output:
                onOutput(message.Seq, message.Text ?? "");
                break;
        }
    }

    private Task<TerminalSnapshot?> RequestSnapshot(HostPipe pipe)
    {
        var pending = new TaskCompletionSource<TerminalSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        // As respostas chegam pela ordem dos pedidos.
        lock (_snapshots)
        {
            _snapshots.Enqueue(pending);
            pipe.Send(new(HostMessageType.Attach));
        }
        return pending.Task;
    }

    /// <summary>Null se não houver resposta do host neste momento.</summary>
    public async Task<TerminalSnapshot?> Attach()
    {
        _attached = true;
        if (_pipe is not { } pipe) return null;
        try
        {
            return await RequestSnapshot(pipe).WaitAsync(SnapshotTimeout);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    public void Detach()
    {
        _attached = false;
        _pipe?.Send(new(HostMessageType.Detach));
    }

    public void Write(string text) => _pipe?.Send(new(HostMessageType.Input, text));

    public void Resize(int columns, int rows) => _pipe?.Send(new(HostMessageType.Resize, Columns: columns, Rows: rows));

    /// <summary>Pede ao host para terminar o agente. Se ele não responder, termina o host, e o job object leva o agente.</summary>
    public async Task Kill()
    {
        _pipe?.Send(new(HostMessageType.Kill));
        for (var end = DateTime.UtcNow + KillTimeout; DateTime.UtcNow < end; await Task.Delay(PollDelay))
            if (!HostFiles.IsAlive(directory)) return;
        try
        {
            using var process = Process.GetProcessById(HostFiles.ReadProcessId(directory));
            if (HostFiles.IsAlive(directory)) process.Kill();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception or IOException)
        {
            // Acabou entretanto.
        }
    }

    /// <summary>Larga o host sem o parar.</summary>
    public void Dispose()
    {
        _stopping.Cancel();
        _pipe?.Dispose();
    }
}
