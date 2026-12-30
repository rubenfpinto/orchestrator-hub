namespace Orchestrator.Runner.Sessions;

/// <summary>Lê partes de um ficheiro em que outro programa está a acrescentar linhas.</summary>
public static class JsonLines
{
    /// <summary>De from até to (ou ao fim). Null se o ficheiro não existe, não se pode ler ou ficou mais curto do que from.</summary>
    public static byte[]? Read(string file, long from, long to = long.MaxValue)
    {
        try
        {
            // O agente está a escrever nele, e pode querer apagá-lo.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var end = Math.Min(stream.Length, to);
            if (end < from) return null;
            var bytes = new byte[end - from];
            stream.Position = from;
            var read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            return read == bytes.Length ? bytes : bytes[..read];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>As linhas completas, cada uma com a posição onde começa. O que vier depois da última quebra de linha fica de fora.</summary>
    public static IEnumerable<(long Start, ReadOnlyMemory<byte> Line)> Split(byte[] bytes, long offset)
    {
        for (var start = 0; ;)
        {
            var length = bytes.AsSpan(start).IndexOf((byte)'\n');
            if (length < 0) yield break;
            yield return (offset + start, bytes.AsMemory(start, length));
            start += length + 1;
        }
    }
}
