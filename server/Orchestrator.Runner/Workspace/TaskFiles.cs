using System.Text.RegularExpressions;
using Orchestrator.Contracts;

namespace Orchestrator.Runner.Workspace;

/// <summary>Lê as tasks (docs/tasks/*.md) de um repositório.</summary>
public static partial class TaskFiles
{
    /// <summary>Uma ideia por detalhar não se pode lançar; também é o estado de uma task sem estado.</summary>
    public const string ReadyStatus = "pronta";
    public const string NotReadyStatus = "por-detalhar";

    [GeneratedRegex(@"\A---\r?\n(.*?)\r?\n---[ \t]*(?:\r?\n|\z)", RegexOptions.Singleline)]
    private static partial Regex Frontmatter();

    [GeneratedRegex(@"^([A-Za-z_][\w-]*)\s*:\s*(.*)$")]
    private static partial Regex Field();

    [GeneratedRegex(@"^#\s+(.+)$", RegexOptions.Multiline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^\d+")]
    private static partial Regex Number();

    [GeneratedRegex(@"\s#")]
    private static partial Regex Comment();

    public static bool IsTaskFile(string? name) =>
        name is not null && name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && !name.StartsWith('.')
        && name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) < 0
        && !name.Equals("README.md", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<TaskInfo> List(string docsPath)
    {
        var dir = Path.Combine(docsPath, "tasks");
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir).Select(f => Path.GetFileName(f)).Where(IsTaskFile)
            .Select(f => Parse(f, File.ReadAllText(Path.Combine(dir, f))).Task)
            .OrderBy(t => int.TryParse(t.Id, out var n) ? n : int.MaxValue).ThenBy(t => t.File, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static int Count(string docsPath)
    {
        var dir = Path.Combine(docsPath, "tasks");
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir).Count(f => IsTaskFile(Path.GetFileName(f))) : 0;
    }

    public static TaskDetail Read(string docsPath, string? file)
    {
        var path = IsTaskFile(file) ? Path.Combine(docsPath, "tasks", file!) : null;
        if (path is null || !File.Exists(path)) throw new CommandException(ErrorCodes.TaskNotFound, file);
        return Parse(file!, File.ReadAllText(path));
    }

    /// <summary>Os campos do cabeçalho de um documento, e o resto do texto.</summary>
    public static (IReadOnlyDictionary<string, string> Fields, string Body) Split(string text)
    {
        var meta = new Dictionary<string, string>();
        var match = Frontmatter().Match(text);
        var body = match.Success ? text[match.Length..] : text;
        if (match.Success)
        {
            foreach (var line in match.Groups[1].Value.Split('\n'))
            {
                var field = Field().Match(line.TrimEnd('\r'));
                if (field.Success) meta[field.Groups[1].Value] = Clean(field.Groups[2].Value);
            }
        }
        return (meta, body);
    }

    public static TaskDetail Parse(string file, string text)
    {
        var (meta, body) = Split(text);
        string Get(string key) => meta.GetValueOrDefault(key) ?? "";
        var heading = Heading().Match(body);
        var info = new TaskInfo(
            file,
            Get("id") is { Length: > 0 } id ? id : Number().Match(file).Value,
            Get("title") is { Length: > 0 } title ? title : heading.Success ? heading.Groups[1].Value.Trim() : Path.GetFileNameWithoutExtension(file),
            Get("status") is { Length: > 0 } status ? status : NotReadyStatus,
            Get("priority"),
            Get("type"));
        return new TaskDetail(info, body);
    }

    private static string Clean(string value)
    {
        var v = value.Trim();
        if (v.Length > 1 && v[0] is '"' or '\'')
        {
            var end = v.IndexOf(v[0], 1);
            return end > 0 ? v[1..end] : v;
        }
        var comment = Comment().Match(v);
        return (comment.Success ? v[..comment.Index] : v).Trim();
    }
}
