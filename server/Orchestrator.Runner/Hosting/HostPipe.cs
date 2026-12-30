using System.IO.Pipes;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Orchestrator.Runner.Hosting;

[JsonConverter(typeof(JsonStringEnumConverter<HostMessageType>))]
public enum HostMessageType
{
    /// <summary>Valor por omissão, que não se escreve no JSON: os outros vão sempre escritos.</summary>
    Unknown,
    // Do runner para o host.
    Attach, Detach, Input, Resize, Kill,
    // Do host para o runner.
    Started, Snapshot, Output,
}

/// <summary>
/// Uma linha JSON no pipe. Depois de uma actualização, um runner novo fala com hosts antigos:
/// só se podem acrescentar campos e tipos, nunca mudar os que existem.
/// </summary>
public sealed record HostMessage(HostMessageType Type, string? Text = null, long Seq = 0, int Columns = 0, int Rows = 0);

/// <summary>Uma ligação entre o runner e um host, igual dos dois lados.</summary>
public sealed class HostPipe(PipeStream stream) : IDisposable
{
    /// <summary>Se o outro lado deixar de ler, a ligação cai em vez de a fila crescer sem limite ou de o agente parar.</summary>
    private const int MaxPending = 4096;
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(2);
    private static readonly UTF8Encoding Utf8 = new(false);
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    private readonly Channel<HostMessage> _outbox = Channel.CreateBounded<HostMessage>(new BoundedChannelOptions(MaxPending) { SingleReader = true });
    private Task _writing = Task.CompletedTask;

    public void Send(HostMessage message)
    {
        if (!_outbox.Writer.TryWrite(message)) Dispose();
    }

    /// <summary>Entrega as mensagens recebidas até a ligação acabar. Nunca falha por a ligação cair.</summary>
    public async Task Run(Action<HostMessage> onMessage)
    {
        _writing = WriteOutbox();
        try
        {
            using var reader = new StreamReader(stream, Utf8, false, 16 * 1024, true);
            while (await reader.ReadLineAsync() is { } line)
                if (Parse(line) is { } message) onMessage(message);
        }
        catch (Exception e) when (IsClosed(e))
        {
            // O outro lado fechou.
        }
        finally
        {
            Dispose();
        }
    }

    private static bool IsClosed(Exception e) => e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException;

    private static HostMessage? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<HostMessage>(line, Json);
        }
        catch (JsonException)
        {
            // Um tipo que esta versão não conhece, ou uma linha cortada a meio.
            return null;
        }
    }

    private async Task WriteOutbox()
    {
        try
        {
            await foreach (var message in _outbox.Reader.ReadAllAsync())
                await stream.WriteAsync(Utf8.GetBytes(JsonSerializer.Serialize(message, Json) + '\n'));
        }
        catch (Exception e) when (IsClosed(e))
        {
            Dispose();
        }
    }

    /// <summary>Fecha depois de o outro lado ler o que falta, sem esperar para sempre por ele.</summary>
    public async Task Finish()
    {
        _outbox.Writer.TryComplete();
        try
        {
            await _writing.WaitAsync(DrainTimeout);
            // Nos outros sistemas, o que já foi escrito chega ao outro lado mesmo depois de fechar.
            if (OperatingSystem.IsWindows()) await Task.Run(stream.WaitForPipeDrain).WaitAsync(DrainTimeout);
        }
        catch (Exception e) when (e is TimeoutException || IsClosed(e))
        {
            // O runner já não está a ler; a saída completa está no log.
        }
        Dispose();
    }

    public void Dispose()
    {
        _outbox.Writer.TryComplete();
        stream.Dispose();
    }
}
