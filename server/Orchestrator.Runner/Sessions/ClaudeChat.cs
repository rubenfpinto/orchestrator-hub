using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Orchestrator.Contracts;

namespace Orchestrator.Runner.Sessions;

/// <summary>
/// A conversa de uma sessão, lida do ficheiro que o Claude Code grava (o mesmo do ClaudeUsage). O ficheiro pode ter
/// muitos megabytes: lê-se do fim para o princípio, por páginas. O formato não está documentado: o que não se
/// percebe é ignorado, e fica sempre o terminal.
/// </summary>
public static class ClaudeChat
{
    private const int PageItems = 60;
    private const int FirstRead = 256 * 1024, LargestRead = 16 * 1024 * 1024;
    /// <summary>Quem ficou mais para trás do que isto recebe a última página em vez de tudo o que perdeu.</summary>
    private const int MaxCatchUp = 2 * 1024 * 1024;
    /// <summary>Uma chamada à espera de resposta está sempre perto do fim.</summary>
    private const int ResultRead = 1024 * 1024;
    /// <summary>Uma linha pode ter várias partes: o ID é a posição da linha vezes isto, mais a posição da parte.</summary>
    private const int PartsPerLine = 1000;
    private const int MaxSummary = 200, MaxDetail = 4000, MaxText = 60_000;
    /// <summary>O Claude Code junta isto quando uma conversa retomada acabou a meio.</summary>
    private const string Filler = "No response requested.", FillerModel = "<synthetic>";
    private const string Interrupted = "[Request interrupted by user";
    /// <summary>Mensagens que o Claude Code grava em nome do utilizador, mas que ele não escreveu.</summary>
    private static readonly string[] Internal = ["<command-", "<local-command-", "<task-notification", "<system-reminder", "Caveat: The messages below"];
    /// <summary>O que melhor diz o que uma ferramenta fez, por ordem de preferência.</summary>
    private static readonly string[] Subjects = ["description", "file_path", "notebook_path", "path", "command", "pattern", "query", "url", "prompt"];
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Dentro da pasta de trabalho basta o caminho relativo; fora dela, quem lê tem de o ver inteiro.</summary>
    public static string Relative(string path, string folder)
    {
        if (folder.Length == 0 || !Path.IsPathFullyQualified(path)) return path;
        var relative = Path.GetRelativePath(folder, path);
        return relative.StartsWith("..", StringComparison.Ordinal) ? path : relative;
    }

    private sealed record Part(ChatItem? Item, ChatToolResult? Result);

    /// <summary>A última página, ou a que acaba em before.</summary>
    /// <param name="folder">A pasta de trabalho, para abreviar os caminhos.</param>
    public static ChatPage Last(string file, string folder, long? before = null)
    {
        var end = before ?? long.MaxValue;
        for (long size = FirstRead; ; size *= 4)
        {
            var length = File.Exists(file) ? Math.Min(new FileInfo(file).Length, end) : 0;
            var from = Math.Max(0, length - size);
            if (length == 0 || JsonLines.Read(file, from, length) is not { } bytes) return new ChatPage(0, 0, false, [], []);
            var lines = JsonLines.Split(bytes, from).ToList();
            var next = lines.Count == 0 ? length : lines[^1].Start + lines[^1].Line.Length + 1;
            // A primeira linha só está inteira se a leitura começou no início do ficheiro.
            if (from > 0 && lines.Count > 0) lines.RemoveAt(0);

            var parts = new List<Part>();
            var start = next;
            var items = 0;
            for (var i = lines.Count - 1; i >= 0 && items < PageItems; i--)
            {
                var line = ReadLine(lines[i].Start, lines[i].Line, folder);
                parts.InsertRange(0, line);
                items += line.Count(p => p.Item is not null);
                start = lines[i].Start;
            }
            if (items < PageItems && from > 0 && size < LargestRead) continue;
            return Page(start, next, start > 0, parts);
        }
    }

    /// <summary>O que apareceu depois de after. Null se o ficheiro já não é o mesmo ou se é demasiado.</summary>
    public static ChatPage? After(string file, string folder, long after)
    {
        if (JsonLines.Read(file, after, after + MaxCatchUp) is not { } bytes || bytes.Length == MaxCatchUp) return null;
        var lines = JsonLines.Split(bytes, after).ToList();
        var next = lines.Count == 0 ? after : lines[^1].Start + lines[^1].Line.Length + 1;
        return Page(after, next, after > 0, lines.SelectMany(l => ReadLine(l.Start, l.Line, folder)).ToList());
    }

    /// <summary>
    /// A conversa já tem o resultado desta chamada, posterior ao pedido. É a única marca de uma recusa com
    /// comentário no terminal: não há nenhum evento para ela.
    /// </summary>
    public static bool HasResult(string file, string tool, JsonElement input, DateTimeOffset since)
    {
        var length = File.Exists(file) ? new FileInfo(file).Length : 0;
        var from = Math.Max(0, length - ResultRead);
        if (length == 0 || JsonLines.Read(file, from) is not { } bytes) return false;
        var calls = new HashSet<string>();
        foreach (var (_, line) in JsonLines.Split(bytes, from))
        {
            if (line.Span.IndexOf("\"tool_"u8) < 0) continue;
            try
            {
                using var json = JsonDocument.Parse(line);
                var root = json.RootElement;
                if (!root.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) continue;
                foreach (var part in content.EnumerateArray())
                {
                    if (Text(part, "type") == "tool_use" && Text(part, "name") == tool && Text(part, "id") is { } id && part.TryGetProperty("input", out var used) && JsonElement.DeepEquals(used, input)) calls.Add(id);
                    else if (Text(part, "type") == "tool_result" && calls.Contains(Text(part, "tool_use_id") ?? "") && DateTimeOffset.TryParse(Text(root, "timestamp"), out var at) && at > since) return true;
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                // A primeira linha pode estar cortada.
            }
        }
        return false;
    }

    private static ChatPage Page(long start, long end, bool more, List<Part> parts) =>
        new(start, end, more, parts.Select(p => p.Item).OfType<ChatItem>().ToList(), parts.Select(p => p.Result).OfType<ChatToolResult>().ToList());

    private static List<Part> ReadLine(long start, ReadOnlyMemory<byte> line, string folder)
    {
        // Quase todas as outras linhas são registos internos, e algumas são enormes.
        if (line.Span.IndexOf("\"message\""u8) < 0) return [];
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            var type = Text(root, "type");
            if (type is not ("user" or "assistant") || IsTrue(root, "isSidechain") || IsTrue(root, "isMeta") || IsTrue(root, "isCompactSummary")
                || IsTrue(root, "isVisibleInTranscriptOnly") || !root.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content)) return [];
            if (Text(message, "model") == FillerModel && line.Span.IndexOf(Encoding.UTF8.GetBytes(Filler)) >= 0) return [];
            DateTimeOffset? at = DateTimeOffset.TryParse(Text(root, "timestamp"), out var time) ? time : null;
            var id = start * PartsPerLine;
            if (content.ValueKind == JsonValueKind.String) return [new(Message(id, type, content.GetString()!, at), null)];
            if (content.ValueKind != JsonValueKind.Array) return [];
            return content.EnumerateArray().Take(PartsPerLine).Select((part, i) => Text(part, "type") switch
            {
                "text" => new Part(Message(id + i, type, Text(part, "text") ?? "", at), null),
                "tool_use" when Text(part, "id") is { } tool && part.TryGetProperty("input", out var input) =>
                    new Part(new ChatItem(id + i, ChatRole.Tool, Summary(input, folder), at, tool, Text(part, "name"), Cut(JsonSerializer.Serialize(input, Readable), MaxDetail)), null),
                "tool_result" when Text(part, "tool_use_id") is { } tool => new Part(null, new ChatToolResult(tool, Cut(ResultText(part), MaxDetail), IsTrue(part, "is_error"))),
                _ => new Part(null, null),
            }).ToList();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    private static ChatItem? Message(long id, string type, string text, DateTimeOffset? at)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (type == "assistant") return new ChatItem(id, ChatRole.Agent, Cut(text, MaxText), at);
        if (text.StartsWith(Interrupted, StringComparison.Ordinal)) return new ChatItem(id, ChatRole.Interrupted, "", at);
        return Internal.Any(i => text.StartsWith(i, StringComparison.Ordinal)) ? null : new ChatItem(id, ChatRole.User, Cut(text, MaxText), at);
    }

    /// <summary>Uma linha que diz o que a ferramenta fez.</summary>
    public static string Summary(JsonElement input, string folder)
    {
        if (input.ValueKind != JsonValueKind.Object) return "";
        var subject = Subjects.Select(name => Text(input, name)).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
        return Cut(Relative(subject.Trim(), folder).Split('\n')[0].TrimEnd(), MaxSummary);
    }

    private static string ResultText(JsonElement part)
    {
        if (!part.TryGetProperty("content", out var content)) return "";
        if (content.ValueKind == JsonValueKind.String) return content.GetString()!;
        return content.ValueKind != JsonValueKind.Array ? "" : string.Join('\n', content.EnumerateArray().Select(c => Text(c, "text") ?? $"[{Text(c, "type")}]"));
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + " …";

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsTrue(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
