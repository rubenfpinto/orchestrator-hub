using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Orchestrator.Contracts;

namespace Orchestrator.Runner.Workspace;

/// <summary>Erro esperado de um comando; o código chega à interface, que o traduz.</summary>
public sealed class CommandException(string code, string? detail = null) : Exception(detail ?? code)
{
    public string Code { get; } = code;
    public string? Detail { get; } = detail;
}

public sealed record LocalSettings
{
    public List<string> DocsDirs { get; init; } = ["docs", ""];
    public List<string> EnvRemove { get; init; } = [];
}

public sealed record AgentProfile
{
    public string Label { get; init; } = "";
    public string? ConfigDir { get; init; }
}

public sealed record AgentArguments
{
    public List<List<string>> Launch { get; init; } = [];
    public List<List<string>> Resume { get; init; } = [];
}

public sealed record AgentDefinition
{
    public string Label { get; init; } = "";
    public string Command { get; init; } = "";
    public string? ConfigDirEnv { get; init; }
    public List<string> Models { get; init; } = [];
    public List<string> Efforts { get; init; } = [];
    /// <summary>"flag" = numa opção do CLI; "firstMessage" = num ficheiro que a primeira mensagem manda ler.</summary>
    public string SystemPrompt { get; init; } = "firstMessage";
    /// <summary>"preset" = o ID da sessão é escolhido aqui; "none" = o CLI não o permite.</summary>
    public string SessionId { get; init; } = "none";
    public bool ActivityHooks { get; init; }
    public AgentArguments Args { get; init; } = new();
    public Dictionary<string, AgentProfile> Profiles { get; init; } = [];
    public string? DefaultProfile { get; init; }

    public bool PresetsSessionId => SessionId == "preset";
}

public sealed record AgentsFile
{
    public Dictionary<string, AgentDefinition> Agents { get; init; } = [];
}

public sealed record ProjectDefinition
{
    [JsonIgnore] public string Id { get; init; } = "";
    public string? Name { get; init; }
    public string RepoPath { get; init; } = "";
    public List<string> DefaultCategories { get; init; } = [];
    public string? DefaultAgent { get; init; }
    public string? DefaultProfile { get; init; }
    public bool Archived { get; init; }
    public string? DocsDir { get; init; }

    [JsonIgnore] public string DisplayName => Name ?? Id;
}

/// <summary>Lê os dados locais do Orchestrator, no mesmo formato da versão 1. Nunca escreve neles.</summary>
public sealed partial class LocalData(RunnerOptions options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip };

    public string Root { get; } = Path.GetFullPath(options.DataRoot);
    public string GlobalDir => Path.Combine(Root, "global");
    public string ProjectDir(string id) => Path.Combine(Root, "projects", id);

    [GeneratedRegex(@"^[\p{L}\p{N} ._-]{1,100}$")]
    private static partial Regex SafeName();

    /// <summary>Um só nome de pasta ou ficheiro, sem caminhos.</summary>
    public static bool IsSafeName(string? s) => s is not null and not "." and not ".." && SafeName().IsMatch(s);

    public LocalSettings Settings() => Read<LocalSettings>(Path.Combine(Root, "settings.json"));

    public Dictionary<string, AgentDefinition> Agents() => Read<AgentsFile>(Path.Combine(Root, "agents.json")).Agents;

    public AgentDefinition Agent(string id) =>
        Agents().GetValueOrDefault(id) ?? throw new CommandException(ErrorCodes.AgentNotFound, id);

    /// <summary>Pasta de login do perfil; null = o login normal do agente.</summary>
    public string? ConfigDir(AgentProfile profile) =>
        string.IsNullOrEmpty(profile.ConfigDir) ? null : Path.GetFullPath(profile.ConfigDir, Root);

    public IReadOnlyList<ProjectDefinition> Projects()
    {
        var dir = Path.Combine(Root, "projects");
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateDirectories(dir)
            .Select(d => Path.GetFileName(d))
            .Where(id => IsSafeName(id) && File.Exists(Path.Combine(dir, id, "project.json")))
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .Select(Project)
            .ToList();
    }

    public ProjectDefinition Project(string id)
    {
        var file = IsSafeName(id) ? Path.Combine(ProjectDir(id), "project.json") : null;
        if (file is null || !File.Exists(file)) throw new CommandException(ErrorCodes.ProjectNotFound, id);
        return Read<ProjectDefinition>(file) with { Id = id };
    }

    /// <summary>Pasta dos documentos ("" = raiz): a do project.json, ou a primeira das docsDirs que já os tenha.</summary>
    public string DocsDir(ProjectDefinition project)
    {
        if (project.DocsDir is not null && IsDocsDir(project.DocsDir)) return project.DocsDir;
        var candidates = Settings().DocsDirs.Where(IsDocsDir).ToList();
        return candidates.FirstOrDefault(d => HasDocuments(Path.Combine(project.RepoPath, d))) ?? candidates.FirstOrDefault() ?? "";
    }

    private static bool IsDocsDir(string d) => d == "" || d.Split('/').All(IsSafeName);

    private static bool HasDocuments(string dir) =>
        File.Exists(Path.Combine(dir, "CONTEXT.md")) || File.Exists(Path.Combine(dir, "ROADMAP.md")) || Directory.Exists(Path.Combine(dir, "tasks"));

    public static string? ReadText(string file) => File.Exists(file) ? File.ReadAllText(file) : null;

    private static T Read<T>(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) ?? throw new JsonException("Empty file");
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Só o nome: o caminho completo não sai do PC.
            throw new CommandException(ErrorCodes.RunnerError, $"{Path.GetFileName(file)}: {e.GetType().Name}");
        }
    }
}
