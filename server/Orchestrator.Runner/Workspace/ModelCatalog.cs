using System.Text.Json;
using System.Text.RegularExpressions;
using Orchestrator.Contracts;
using Orchestrator.Runner.Sessions;

namespace Orchestrator.Runner.Workspace;

/// <summary>
/// Os modelos e efforts que um perfil pode usar, e o que acontece quando não se escolhe nada.
/// No Claude Code a lista vem da cópia do catálogo que ele guarda por conta. É uma cache interna dele: se faltar
/// ou mudar de formato, fica a lista do agents.json.
/// </summary>
public sealed partial class ModelCatalog(LocalData data, Accounts accounts)
{
    private const string ModelVariable = "ANTHROPIC_MODEL";
    private const string MainSection = "main";
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>O sufixo de um modelo, como "[1m]".</summary>
    [GeneratedRegex(@"\[[^\]]*\]$")]
    private static partial Regex Suffix();

    private sealed record CatalogModel(string Id, string Name, bool Older, string? Badge, IReadOnlyList<string> Efforts, string? DefaultEffort);

    private sealed record Catalog(IReadOnlyList<CatalogModel> Models, IReadOnlyDictionary<string, string> Aliases)
    {
        public static readonly Catalog Empty = new([], new Dictionary<string, string>());

        /// <summary>"opus" → o ID completo do modelo.</summary>
        public string IdOf(string value)
        {
            var name = Suffix().Replace(value, "");
            return Aliases.GetValueOrDefault(name) ?? name;
        }

        public CatalogModel? Find(string? id) => Models.FirstOrDefault(m => m.Id == id);
    }

    public async Task<ModelList> List(string projectId, string agentId, string profileId)
    {
        var project = data.Project(projectId);
        var agent = data.Agent(agentId);
        var profile = agent.Profiles.GetValueOrDefault(profileId) ?? throw new CommandException(ErrorCodes.AgentNotFound, $"{agentId} / {profileId}");
        ModelOption Plain(string value, string label) => new(value, label, false, null, agent.Efforts, null);
        var configured = new ModelList(ModelSource.Configuration, agent.Models.Select(m => Plain(m, m)).ToList(), null, null);

        if (agent.Probe is not null)
        {
            var listed = (await accounts.Details(agentId, profileId)).Models;
            return listed.Count > 0 ? configured with { Source = ModelSource.Agent, Models = listed.Select(m => Plain(m.Id, m.Name)).ToList() } : configured;
        }
        if (agent.Usage != ClaudeUsage.Source) return configured;

        var folder = ClaudeUsage.ConfigFolder(data.ConfigDir(profile));
        var catalog = ReadCatalog(folder, (await accounts.Details(agentId, profileId)).OrganizationId) ?? Catalog.Empty;
        // Da mais forte para a mais fraca, pela ordem em que o Claude Code as aplica.
        var settings = new List<(SettingOrigin From, JsonElement Values)>();
        void AddSettings(SettingOrigin from, params string[] path)
        {
            if (ReadObject(Path.Combine(path)) is { } values) settings.Add((from, values));
        }
        AddSettings(SettingOrigin.OrchestratorProject, data.ProjectDir(projectId), "settings.json");
        AddSettings(SettingOrigin.RepositoryLocal, project.RepoPath, ".claude", "settings.local.json");
        AddSettings(SettingOrigin.Repository, project.RepoPath, ".claude", "settings.json");
        AddSettings(SettingOrigin.Profile, folder, "settings.json");

        DefaultValue? EffortFor(string modelId)
        {
            foreach (var (from, values) in settings)
            {
                if (Text(Property(Property(values, "modelSettings"), modelId), "effortLevel") is { } specific) return new(specific, from, ForModel: true);
                if (Text(values, "effortLevel") is { } general) return new(general, from);
            }
            return catalog.Find(modelId)?.DefaultEffort is { } recommended ? new(recommended, SettingOrigin.Recommended) : null;
        }

        var model = data.BuildEnvironment(agent, profile).GetValueOrDefault(ModelVariable) is { } variable && !string.IsNullOrWhiteSpace(variable)
            ? new DefaultValue(variable.Trim(), SettingOrigin.Environment)
            : settings.Select(s => Text(s.Values, "model") is { } value ? new DefaultValue(value, s.From) : null).FirstOrDefault(v => v is not null);
        if (model is not null && catalog.Find(catalog.IdOf(model.Value)) is { } known) model = model with { Label = known.Name };
        var effort = model is null ? null : EffortFor(catalog.IdOf(model.Value));

        if (catalog.Models.Count == 0) return configured with { DefaultModel = model, DefaultEffort = effort };
        var aliases = catalog.Aliases.GroupBy(a => a.Value).ToDictionary(g => g.Key, g => g.Last().Key);
        return new ModelList(ModelSource.Catalog, catalog.Models.Select(m => new ModelOption(
            m.Older ? m.Id : aliases.GetValueOrDefault(m.Id, m.Id),
            m.Older ? $"{m.Name} ({m.Id})" : m.Name,
            m.Older, m.Badge, m.Efforts, EffortFor(m.Id))).ToList(), model, effort);
    }

    /// <summary>O catálogo da organização da conta; se não se souber qual é, o mais recente.</summary>
    private static Catalog? ReadCatalog(string folder, string? organizationId)
    {
        var directory = new DirectoryInfo(Path.Combine(folder, "cache", "model-catalog"));
        if (!directory.Exists) return null;
        var files = directory.GetFiles("*-cc.json");
        var file = (organizationId is null ? null : files.FirstOrDefault(f => f.Name.StartsWith(organizationId + "-", StringComparison.OrdinalIgnoreCase)))
            ?? files.MaxBy(f => f.LastWriteTimeUtc);
        if (file is null || ReadObject(file.FullName) is not { } root) return null;

        var config = Property(Property(root, "catalog"), "config");
        if (Property(config, "models") is not { ValueKind: JsonValueKind.Array } list) return null;
        var models =
            from model in list.EnumerateArray()
            let id = Text(model, "id")
            where id is not null
            let runtime = Property(model, "runtime")
            select new CatalogModel(id, Text(model, "name") ?? id, Text(model, "section") != MainSection, Text(Property(model, "badge"), "message"),
                Property(runtime, "effort_levels") is { ValueKind: JsonValueKind.Array } efforts
                    ? efforts.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList() : [],
                Text(runtime, "default_effort"));
        var aliases = new Dictionary<string, string>();
        if (Property(config, "provider_alias_targets") is { ValueKind: JsonValueKind.Object } targets)
            foreach (var alias in targets.EnumerateObject())
                if (Text(alias.Value, "default") is { } target) aliases[alias.Name] = target;
        return new Catalog(models.ToList(), aliases);
    }

    private static JsonElement? ReadObject(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var json = JsonDocument.Parse(File.ReadAllText(file), Lenient);
            return json.RootElement.ValueKind == JsonValueKind.Object ? json.RootElement.Clone() : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static JsonElement? Property(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var property) ? property : null;

    private static string? Text(JsonElement? element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value && value.GetString()!.Trim() is { Length: > 0 } text ? text : null;
}
