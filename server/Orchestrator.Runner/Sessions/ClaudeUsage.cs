using System.Text.Json;
using System.Text.RegularExpressions;
using Orchestrator.Contracts;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner.Sessions;

/// <summary>
/// Tokens das conversas do Claude Code, lidos dos ficheiros que ele próprio grava em
/// &lt;pasta de login&gt;/projects/&lt;pasta de trabalho&gt;/&lt;ID&gt;.jsonl (e, dos subagentes, em &lt;ID&gt;/subagents/).
/// Só lê o que os ficheiros cresceram desde a última vez. Não é para usar de várias threads ao mesmo tempo.
/// </summary>
public sealed partial class ClaudeUsage
{
    /// <summary>Valor de "usage" no agents.json para os agentes que gravam estes ficheiros.</summary>
    public const string Source = "claude-transcript";
    private const string ConfigDirVariable = "CLAUDE_CONFIG_DIR";

    private sealed record Response(TokenUsage Tokens, DateTimeOffset? At);

    private sealed class FileState
    {
        /// <summary>Até ao fim da última linha completa: uma linha a meio é lida outra vez.</summary>
        public long Offset;
        /// <summary>Por ID: a mesma resposta aparece em várias linhas, e conta a última.</summary>
        public readonly Dictionary<string, Response> Responses = [];
        public long Context;
        public string? Model;
    }

    private readonly Dictionary<string, FileState> _files = new(PathRules.Comparer);
    private readonly HashSet<string> _used = new(PathRules.Comparer);

    [GeneratedRegex("[^A-Za-z0-9]")]
    private static partial Regex NotAlphanumeric();

    /// <summary>A pasta de login de um perfil; null = o login normal do Claude Code.</summary>
    public static string ConfigFolder(string? configDir) =>
        configDir ?? Environment.GetEnvironmentVariable(ConfigDirVariable)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    public static string ConversationFile(string? configDir, string workingDirectory, string conversationId) =>
        Path.Combine(ConfigFolder(configDir), "projects", NotAlphanumeric().Replace(workingDirectory, "-"), conversationId + ".jsonl");

    /// <summary>O total da conversa e a parte dela desde uma certa hora. Null se a conversa ainda não existe.</summary>
    public (TokenUsage Total, TokenUsage Since)? Read(string file, DateTimeOffset since)
    {
        if (ReadFile(file) is not { } main) return null;
        var parts = new List<FileState> { main };
        var subagents = Path.Combine(Path.ChangeExtension(file, null), "subagents");
        if (Directory.Exists(subagents))
            parts.AddRange(Directory.EnumerateFiles(subagents, "*.jsonl", SearchOption.AllDirectories).Select(ReadFile).OfType<FileState>());

        TokenUsage total = new(), recent = new();
        foreach (var response in parts.SelectMany(p => p.Responses.Values))
        {
            total = total.Add(response.Tokens);
            if (response.At >= since) recent = recent.Add(response.Tokens);
        }
        return (total with { Context = main.Context, Model = main.Model }, recent);
    }

    /// <summary>Esquece os ficheiros que não foram pedidos desde a última chamada.</summary>
    public void ForgetUnused()
    {
        foreach (var file in _files.Keys.Where(f => !_used.Contains(f)).ToList()) _files.Remove(file);
        _used.Clear();
    }

    private FileState? ReadFile(string file)
    {
        _used.Add(file);
        var state = _files.GetValueOrDefault(file) ?? new FileState();
        var bytes = JsonLines.Read(file, state.Offset);
        if (bytes is null && state.Offset > 0)
        {
            // Ficou mais curto: é outra conversa.
            state = new FileState();
            bytes = JsonLines.Read(file, 0);
        }
        if (bytes is null) return null;
        _files[file] = state;
        foreach (var (start, line) in JsonLines.Split(bytes, state.Offset))
        {
            ReadLine(state, line);
            state.Offset = start + line.Length + 1;
        }
        return state;
    }

    private static void ReadLine(FileState state, ReadOnlyMemory<byte> line)
    {
        // Quase todas as linhas não interessam, e algumas são enormes.
        if (line.Span.IndexOf("\"usage\""u8) < 0) return;
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            if (Text(root, "type") != "assistant" || !root.TryGetProperty("message", out var message) || Text(message, "id") is not { } id
                || !message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return;
            var tokens = new TokenUsage(
                Number(usage, "input_tokens"), Number(usage, "cache_creation_input_tokens"),
                Number(usage, "cache_read_input_tokens"), Number(usage, "output_tokens"), 1);
            state.Responses[id] = new Response(tokens, DateTimeOffset.TryParse(Text(root, "timestamp"), out var at) ? at : null);
            state.Context = tokens.Input + tokens.CacheWrite + tokens.CacheRead + tokens.Output;
            // "<synthetic>": mensagens que não vieram de nenhum modelo.
            if (Text(message, "model") is { } model && !model.StartsWith('<')) state.Model = model;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Uma linha que não se percebe não estraga a contagem das outras.
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;
}
