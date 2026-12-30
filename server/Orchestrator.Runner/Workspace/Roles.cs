using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Orchestrator.Contracts;
using Orchestrator.Runner.Hosting;
using Orchestrator.Runner.Setup;

namespace Orchestrator.Runner.Workspace;

/// <param name="File">O nome do ficheiro em global/, como nas partes das instruções.</param>
public sealed record Role(RoleInfo Info, string Instructions, string File);

/// <summary>
/// Os papéis dos agentes: global/roles/*.md. Os que vêm com o programa existem sempre, porque os dados locais de quem já
/// usava a aplicação não recebem exemplos novos; um ficheiro local com o mesmo nome vale mais.
/// </summary>
public sealed partial class Roles(LocalData data)
{
    public const string Manager = "manager";
    private const int MaxInstructions = 20_000;

    /// <summary>Os que vêm com o programa, pela ordem em que se mostram, e o tipo de sessão em que cada um é o predefinido.</summary>
    private static readonly (string Id, SessionKind? DefaultFor)[] Included =
        [("developer", SessionKind.Task), ("reviewer", SessionKind.Review), ("architect", SessionKind.Detail), ("designer", null), ("tests", null), ("documentation", null), (Manager, SessionKind.Manager)];

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")]
    private static partial Regex Id();

    /// <summary>Um modelo ou um effort: vai para a linha de comandos.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\[\]-]{0,99}$")]
    private static partial Regex Value();

    [GeneratedRegex(@"^[\p{L}\p{N}][\p{L}\p{N} /.&()_-]{0,59}$")]
    private static partial Regex Name();

    private readonly Lock _lock = new();

    private string Local(string id) => Path.Combine(data.GlobalDir, "roles", id + ".md");
    private static string Original(string id) => Path.Combine(LocalDataSetup.ExamplesDir, "global", "roles", id + ".md");

    private string? Text(string id) => LocalData.ReadText(Local(id)) ?? LocalData.ReadText(Original(id));

    public IReadOnlyList<RoleInfo> List()
    {
        var folder = new DirectoryInfo(Path.Combine(data.GlobalDir, "roles"));
        var own = folder.Exists ? folder.EnumerateFiles("*.md").Select(f => Path.GetFileNameWithoutExtension(f.Name)).Where(id => Id().IsMatch(id)) : [];
        var ids = Included.Select(r => r.Id).Concat(own.Order(StringComparer.Ordinal)).Distinct();
        return ids.Select(id =>
        {
            try
            {
                return Text(id) is { } text ? Parse(id, text).Info : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Um ficheiro a ser editado não pode impedir o resto do retrato do PC.
                return null;
            }
        }).OfType<RoleInfo>().ToList();
    }

    public Role Get(string id) => Parse(id, Existing(id));

    private string Existing(string? id) =>
        id is not null && Id().IsMatch(id) && Text(id) is { } text ? text : throw new CommandException(ErrorCodes.RoleNotFound);

    public static string? DefaultFor(SessionKind kind) => Included.FirstOrDefault(r => r.DefaultFor == kind).Id;

    private static Role Parse(string id, string text)
    {
        var (fields, body) = TaskFiles.Split(text);
        string? Field(string name) => fields.GetValueOrDefault(name) is { Length: > 0 } value ? value : null;
        string? Checked(string name) => Field(name) is { } value && Value().IsMatch(value) ? value : null;
        var info = new RoleInfo(id, Field("name") ?? id, Checked("model"), Checked("effort"),
            !string.Equals(Field("canEdit"), "false", StringComparison.OrdinalIgnoreCase), Included.FirstOrDefault(r => r.Id == id).DefaultFor);
        return new Role(info, body.Trim(), $"roles/{id}.md");
    }

    public RoleDetail Detail(string id)
    {
        var text = Existing(id);
        var role = Parse(id, text);
        return new RoleDetail(role.Info, role.Instructions, Version(text), LocalData.ReadText(Original(id)) is { } original && Lines(original) != Lines(text));
    }

    private static string Lines(string text) => text.ReplaceLineEndings("\n");

    private static string Version(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    /// <summary>Muda um papel que já existe. Só estes campos: um papel não pode levar comandos nem caminhos.</summary>
    public RoleDetail Save(string id, RoleChange change)
    {
        lock (_lock)
        {
            var text = Existing(id);
            // Podia ter sido mudado no PC, ou noutro browser, desde que foi lido.
            if (Version(text) != change.Version) throw new CommandException(ErrorCodes.RoleChanged);
            var (name, instructions) = ((change.Name ?? "").Trim(), Lines(change.Instructions ?? "").Trim());
            static bool Allowed(string? value) => string.IsNullOrEmpty(value) || Value().IsMatch(value);
            if (!Name().IsMatch(name) || !Allowed(change.Model) || !Allowed(change.Effort) || instructions.Length > MaxInstructions
                || instructions.Any(c => char.IsControl(c) && c is not ('\n' or '\t'))) throw new CommandException(ErrorCodes.InvalidRequest);
            Directory.CreateDirectory(Path.GetDirectoryName(Local(id))!);
            HostFiles.WriteWhole(Local(id), $"---\nname: {name}\nmodel: {change.Model}\neffort: {change.Effort}\ncanEdit: {(change.CanEdit ? "true" : "false")}\n---\n{instructions}\n");
            return Detail(id);
        }
    }

    /// <summary>Volta ao que vem com o programa.</summary>
    public RoleDetail Restore(string id)
    {
        lock (_lock)
        {
            Existing(id);
            if (!File.Exists(Original(id))) throw new CommandException(ErrorCodes.RoleNotFound);
            File.Delete(Local(id));
            return Detail(id);
        }
    }
}
