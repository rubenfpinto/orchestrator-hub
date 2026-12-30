using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Orchestrator.Contracts;
using Orchestrator.Runner.Hosting;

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
    /// <summary>Pasta dos projectos; as cópias isoladas ficam dentro dela, em .worktrees.</summary>
    public string? DevRoot { get; init; }
    public List<string> EnvRemove { get; init; } = [];
    /// <summary>Quanto tempo o quadro espera antes de lançar um agente, para se poder cancelar.</summary>
    public int BoardCountdownSeconds { get; init; } = 8;
    public int TasksPerPage { get; init; } = DefaultTasksPerPage;
    private const int DefaultTasksPerPage = 20;
    [JsonIgnore] public int PageSize => TasksPerPage > 0 ? TasksPerPage : DefaultTasksPerPage;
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
    public List<List<string>> Login { get; init; } = [];
    /// <summary>Comando que devolve a conta em JSON.</summary>
    public List<List<string>>? Status { get; init; }
}

/// <summary>Para agentes sem comando de conta: um comando de texto que mostra se há login, e o log onde o agente escreve o email.</summary>
public sealed record AgentProbe
{
    public List<string> Args { get; init; } = [];
    public string NotLoggedIn { get; init; } = "";
    public string? EmailLog { get; init; }
    public string? EmailPattern { get; init; }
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
    /// <summary>De onde se lêem os tokens gastos; só existe ClaudeUsage.Source.</summary>
    public string? Usage { get; init; }
    public AgentArguments Args { get; init; } = new();
    public AgentProbe? Probe { get; init; }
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

/// <summary>Lê os dados locais do Orchestrator, no mesmo formato da versão 1. Só escreve os perfis, no agents.json, e o registo dos projectos.</summary>
public sealed partial class LocalData(RunnerOptions options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip };

    public string Root { get; } = Path.GetFullPath(options.DataRoot);
    public string GlobalDir => Path.Combine(Root, "global");
    public string ProjectDir(string id) => Path.Combine(Root, "projects", id);

    private const int MaxLabel = 60;
    /// <summary>O agente de um projecto novo, se existir no agents.json.</summary>
    private const string PreferredAgent = "claude";
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Lock _writeLock = new();
    private string AgentsPath => Path.Combine(Root, "agents.json");

    [GeneratedRegex(@"^[\p{L}\p{N} ._-]{1,100}$")]
    private static partial Regex SafeName();

    /// <summary>Um só nome de pasta ou ficheiro, sem caminhos.</summary>
    public static bool IsSafeName(string? s) => s is not null and not "." and not ".." && SafeName().IsMatch(s);

    public LocalSettings Settings() => Read<LocalSettings>(Path.Combine(Root, "settings.json"));

    public Dictionary<string, AgentDefinition> Agents() => Read<AgentsFile>(AgentsPath).Agents;

    public AgentDefinition Agent(string id) =>
        Agents().GetValueOrDefault(id) ?? throw new CommandException(ErrorCodes.AgentNotFound, id);

    /// <summary>Pasta de login do perfil; null = o login normal do agente.</summary>
    public string? ConfigDir(AgentProfile profile) =>
        string.IsNullOrEmpty(profile.ConfigDir) ? null : Path.GetFullPath(profile.ConfigDir, Root);

    /// <summary>Variáveis de ambiente de um agente: as do runner sem as da envRemove, mais a pasta de login do perfil.</summary>
    public Dictionary<string, string> BuildEnvironment(AgentDefinition agent, AgentProfile profile)
    {
        var remove = Settings().EnvRemove.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (!remove.Contains((string)e.Key)) environment[(string)e.Key] = (string?)e.Value ?? "";
        if (ConfigDir(profile) is { } configDir)
            environment[agent.ConfigDirEnv ?? throw new CommandException(ErrorCodes.InvalidRequest, agent.Label)] = configDir;
        return environment;
    }

    // ---------------------------------------------------------------- perfis

    /// <summary>Cria um perfil com uma pasta de login própria. O ID vem do nome e não muda, porque as sessões referem-se a ele.</summary>
    public ProfileInfo CreateProfile(string agentId, string label) => EditAgent(agentId, agent =>
    {
        label = CheckLabel(label);
        if (string.IsNullOrEmpty((string?)agent["configDirEnv"])) throw new CommandException(ErrorCodes.ProfilesNotSupported, agentId);
        if (agent["profiles"] is not JsonObject profiles) agent["profiles"] = profiles = [];
        var slug = IsolatedCopies.Slug(label);
        var id = slug;
        // Uma pasta que já exista pode ter o login de um perfil retirado à mão.
        for (var n = 2; profiles.ContainsKey(id) || Directory.Exists(Path.Combine(Root, LoginFolder(agentId, id))); n++) id = $"{slug}-{n}";
        profiles[id] = new JsonObject { ["label"] = label, ["configDir"] = LoginFolder(agentId, id) };
        return new ProfileInfo(id, label);
    });

    private static string LoginFolder(string agentId, string profileId) => $"perfis/{agentId}-{profileId}";

    public ProfileInfo RenameProfile(string agentId, string profileId, string label) => EditAgent(agentId, agent =>
    {
        label = CheckLabel(label);
        ProfileOf(agent, agentId, profileId)["label"] = label;
        return new ProfileInfo(profileId, label);
    });

    public ProfileInfo SetDefaultProfile(string agentId, string profileId) => EditAgent(agentId, agent =>
    {
        var profile = ProfileOf(agent, agentId, profileId);
        agent["defaultProfile"] = profileId;
        return new ProfileInfo(profileId, (string?)profile["label"] ?? profileId);
    });

    private static JsonObject ProfileOf(JsonObject agent, string agentId, string profileId) =>
        agent["profiles"]?[profileId] as JsonObject ?? throw new CommandException(ErrorCodes.AgentNotFound, $"{agentId} / {profileId}");

    private static string CheckLabel(string? label)
    {
        label = (label ?? "").Trim();
        return label.Length is > 0 and <= MaxLabel && !label.Any(char.IsControl) ? label : throw new CommandException(ErrorCodes.InvalidRequest);
    }

    /// <summary>Altera só o que é preciso no JSON, para não perder campos que o runner não conhece.</summary>
    private T EditAgent<T>(string agentId, Func<JsonObject, T> change)
    {
        lock (_writeLock)
        {
            var root = Read<JsonObject>(AgentsPath);
            var agent = root["agents"]?[agentId] as JsonObject ?? throw new CommandException(ErrorCodes.AgentNotFound, agentId);
            var result = change(agent);
            WriteJson(AgentsPath, root);
            return result;
        }
    }

    private static void WriteJson(string file, JsonObject json) =>
        HostFiles.WriteWhole(file, json.ToJsonString(Indented).ReplaceLineEndings("\n") + "\n");

    // ---------------------------------------------------------------- projectos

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

    /// <summary>Onde estão os projectos do PC. Sem devRoot, a pasta que contém a do Orchestrator, como na versão 1.</summary>
    private string? ProjectsRoot() =>
        Settings().DevRoot is { Length: > 0 } devRoot ? Path.GetFullPath(devRoot, Root) : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Root));

    /// <summary>Pastas ainda por registar, sem as escondidas (. e _) nem as cópias isoladas de outros repositórios.</summary>
    public IReadOnlyList<string> ProjectFolders()
    {
        var root = new DirectoryInfo(ProjectsRoot() ?? throw new CommandException(ErrorCodes.ProjectFolderMissing));
        if (!root.Exists) throw new CommandException(ErrorCodes.ProjectFolderMissing);
        var projects = Projects();
        var registered = projects.Select(p => FullPath(p.RepoPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return root.EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System })
            .Where(d => IsSafeName(d.Name) && d.Name[0] is not ('.' or '_') && !registered.Contains(FullPath(d.FullName))
                && !projects.Any(p => p.Id.Equals(d.Name, StringComparison.OrdinalIgnoreCase))
                // Num git worktree, .git é um ficheiro e não uma pasta.
                && !File.Exists(Path.Combine(d.FullName, ".git")))
            .Select(d => d.Name)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static string FullPath(string path) => path == "" ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>Regista uma das ProjectFolders. O Hub só escolhe o nome: nunca um caminho.</summary>
    public ProjectDefinition AddProject(string folder)
    {
        lock (_writeLock)
        {
            if (!IsSafeName(folder)) throw new CommandException(ErrorCodes.InvalidRequest);
            if (File.Exists(Path.Combine(ProjectDir(folder), "project.json"))) throw new CommandException(ErrorCodes.ProjectExists, folder);
            if (ProjectFolders().FirstOrDefault(f => f.Equals(folder, StringComparison.OrdinalIgnoreCase)) is not { } name)
                throw new CommandException(ErrorCodes.ProjectFolderMissing, folder);
            var agents = Agents();
            var agent = agents.ContainsKey(PreferredAgent) ? PreferredAgent : agents.Keys.FirstOrDefault();
            var profile = agent is null ? null : agents[agent].DefaultProfile ?? agents[agent].Profiles.Keys.FirstOrDefault();
            Directory.CreateDirectory(ProjectDir(name));
            WriteJson(Path.Combine(ProjectDir(name), "project.json"), new JsonObject
            {
                ["name"] = name,
                ["repoPath"] = Path.Combine(ProjectsRoot()!, name),
                ["defaultCategories"] = new JsonArray(),
                ["defaultAgent"] = agent,
                ["defaultProfile"] = profile,
            });
            return Project(name);
        }
    }

    /// <summary>Um projecto arquivado sai das listas, mas continua registado.</summary>
    public ProjectDefinition ArchiveProject(string id, bool archived)
    {
        lock (_writeLock)
        {
            Project(id);
            var file = Path.Combine(ProjectDir(id), "project.json");
            var json = Read<JsonObject>(file);
            if (archived) json["archived"] = true;
            else json.Remove("archived");
            WriteJson(file, json);
            return Project(id);
        }
    }

    /// <summary>Pasta das cópias isoladas de um projecto. Sem devRoot, fica ao lado do repositório.</summary>
    public string CopiesDir(ProjectDefinition project)
    {
        var root = Settings().DevRoot is { Length: > 0 } devRoot
            ? Path.GetFullPath(devRoot, Root)
            : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.RepoPath))) ?? project.RepoPath;
        return Path.Combine(root, ".worktrees", project.Id);
    }

    /// <summary>Pasta dos documentos ("" = raiz): a do project.json, ou a primeira das docsDirs que já os tenha.</summary>
    public string DocsDir(ProjectDefinition project)
    {
        if (project.DocsDir is not null && IsDocsDir(project.DocsDir)) return project.DocsDir;
        var candidates = Settings().DocsDirs.Where(IsDocsDir).ToList();
        return candidates.FirstOrDefault(d => HasDocuments(Path.Combine(project.RepoPath, d))) ?? candidates.FirstOrDefault() ?? "";
    }

    /// <summary>Onde os documentos devem ficar, estejam lá ou não.</summary>
    public string StandardDocsDir(ProjectDefinition project) =>
        project.DocsDir is not null && IsDocsDir(project.DocsDir) ? project.DocsDir : Settings().DocsDirs.FirstOrDefault(IsDocsDir) ?? "";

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
