using System.Text;
using System.Text.RegularExpressions;
using Orchestrator.Contracts;

namespace Orchestrator.Runner.Workspace;

/// <summary>
/// Os ficheiros e as alterações de um projecto, só para ler. O git diz o que existe, por isso o que ele ignora nunca
/// aparece. Os nomes habituais de segredos também não, mesmo que estejam no git.
/// </summary>
public static partial class ProjectFiles
{
    private const int MaxListed = 1000;
    private const int MaxBytes = 512 * 1024;
    private const int BinaryProbe = 8000;

    /// <summary>Onde se está a ver: o repositório principal ou uma cópia isolada.</summary>
    /// <param name="Copy">Null = repositório principal.</param>
    public sealed record Place(string Folder, CopyLocation? Copy);

    [GeneratedRegex(@"(^|/)(
        \.git | \.ssh | \.aws | \.gnupg | \.azure | \.kube |
        \.env(\..+)? | \.envrc | [^/]+\.env |
        [^/]+\.(pem|key|pfx|p12|ppk|jks|keystore|kdbx|tfstate|publishsettings) |
        id_(rsa|dsa|ecdsa|ed25519)[^/]* |
        \.npmrc | \.pypirc | [._]netrc | \.git-credentials | \.htpasswd |
        (credentials|secrets)(\.(json|ya?ml|toml|ini|xml|txt))?
        )(/|$)", RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Secret();

    /// <summary>Modelos sem valores, feitos para serem lidos.</summary>
    [GeneratedRegex(@"(^|/)\.env\.(example|sample|template)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Template();

    /// <summary>Pelo nome, que é o que se consegue saber: um segredo escrito noutro ficheiro não é detectado.</summary>
    public static bool IsSecret(string path) => Secret().IsMatch(path) && !Template().IsMatch(path);

    /// <summary>Só leitura: sem isto, o git podia escrever no índice enquanto o agente faz um commit.</summary>
    private static Task<GitResult> Run(string folder, params string[] arguments) => Git.Run(folder, ["--no-optional-locks", .. arguments]);

    private static async Task<IReadOnlyList<string>> Paths(string folder, params string[] arguments)
    {
        var result = await Run(folder, arguments);
        return result.Ok ? result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries) : throw new GitException($"git {arguments[0]}: {result.Error.Trim()}");
    }

    private static async Task CheckRepository(string folder)
    {
        if (!(await Run(folder, "rev-parse", "--git-dir")).Ok) throw new CommandException(ErrorCodes.FilesNeedGit);
    }

    // ---------------------------------------------------------------- alterações

    /// <summary>
    /// Com que se compara: no repositório principal, o último commit; numa cópia, o ponto de onde ela partiu, para se
    /// ver também o que o agente já commitou.
    /// </summary>
    private static async Task<string> Base(Place place)
    {
        if (place.Copy is { } copy)
        {
            var common = await Run(place.Folder, "merge-base", $"refs/heads/{copy.BaseBranch}", "HEAD");
            return common.Ok ? common.Text : copy.Base;
        }
        var head = await Run(place.Folder, "rev-parse", "--verify", "--quiet", "HEAD");
        // Ainda sem commits: compara com uma árvore vazia.
        return head.Ok ? head.Text : (await Git.Check(place.Folder, "hash-object", "-t", "tree", "--stdin")).Text;
    }

    private static string[] Diff(string from, params string[] arguments) =>
        ["diff", "--no-ext-diff", "--no-textconv", "--no-color", "--no-renames", "--relative", .. arguments, from, "--"];

    public static async Task<ProjectChanges> Changes(Place place)
    {
        await CheckRepository(place.Folder);
        var from = await Base(place);
        var states = await Paths(place.Folder, Diff(from, "--name-status", "-z"));
        var counts = (await Paths(place.Folder, Diff(from, "--numstat", "-z"))).Select(l => l.Split('\t', 3)).Where(p => p.Length == 3).DistinctBy(p => p[2]).ToDictionary(p => p[2]);
        int? Count(string path, int column) => counts.TryGetValue(path, out var c) && int.TryParse(c[column], out var n) ? n : null;

        var files = new List<ChangedFile>();
        for (var i = 0; i + 1 < states.Count; i += 2)
        {
            var change = states[i][0] switch { 'A' => FileChange.Added, 'D' => FileChange.Deleted, _ => FileChange.Modified };
            files.Add(new ChangedFile(states[i + 1], change, Count(states[i + 1], 0), Count(states[i + 1], 1)));
        }
        // Os que ainda não estão no git. Uma barra no fim é outro repositório, dentro deste.
        files.AddRange((await Paths(place.Folder, "ls-files", "-z", "--others", "--exclude-standard")).Where(p => !p.EndsWith('/')).Select(p => new ChangedFile(p, FileChange.Added, null, null)));

        var visible = files.DistinctBy(f => f.Path).Where(f => !IsSecret(f.Path)).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        return new ProjectChanges(await Git.Branch(place.Folder), place.Copy?.BaseBranch, visible.Take(MaxListed).ToList(),
            files.Where(f => IsSecret(f.Path)).DistinctBy(f => f.Path).Count(), visible.Count > MaxListed);
    }

    /// <summary>As linhas alteradas de um ficheiro, no formato do git e sem o cabeçalho.</summary>
    public static async Task<FileText> Difference(Place place, string path)
    {
        CheckPath(path);
        await CheckRepository(place.Folder);
        var from = await Base(place);
        var tracked = await Paths(place.Folder, [.. Diff(from, "--name-only", "-z"), Literal(path)]);
        if (!tracked.Contains(path))
        {
            var file = await Read(place, path, "--others");
            return file.Text is null ? file : new FileText(string.Concat(Lines(file.Text).Select(l => $"+{l}\n")));
        }
        // Uma pasta trocada por uma ligação para outro sítio.
        if (ThroughLink(place.Folder, path)) throw new CommandException(ErrorCodes.FileNotFound);
        var before = await Run(place.Folder, "cat-file", "-s", $"{from}:./{path}");
        var now = new FileInfo(Path.Combine(place.Folder, path));
        if ((before.Ok && long.TryParse(before.Text, out var size) && size > MaxBytes) || (now.Exists && now.Length > MaxBytes)) return new FileText(null, FileProblem.TooLarge);
        var diff = await Git.Check(place.Folder, ["--no-optional-locks", .. Diff(from), Literal(path)]);
        var start = diff.Output.IndexOf("\n@@", StringComparison.Ordinal);
        if (start >= 0) return new FileText(diff.Output[(start + 1)..]);
        return diff.Output.Contains("\nBinary files ", StringComparison.Ordinal) ? new FileText(null, FileProblem.Binary) : new FileText("");
    }

    private static IEnumerable<string> Lines(string text)
    {
        var lines = text.Split('\n');
        return (lines[^1].Length == 0 ? lines[..^1] : lines).Select(l => l.TrimEnd('\r'));
    }

    // ---------------------------------------------------------------- ficheiros

    /// <summary>O que há numa pasta do projecto; "" é a de cima.</summary>
    public static async Task<FolderContent> Folder(Place place, string folder)
    {
        if (folder.Length > 0) CheckPath(folder);
        await CheckRepository(place.Folder);
        var prefix = folder.Length > 0 ? folder + "/" : "";
        string[] only = folder.Length > 0 ? ["--", Literal(folder)] : [];
        var paths = (await Paths(place.Folder, ["ls-files", "-z", "--cached", "--others", "--exclude-standard", .. only]))
            .Where(p => p.StartsWith(prefix, StringComparison.Ordinal) && !p.EndsWith('/')).Select(p => p[prefix.Length..]).ToList();

        var names = paths.Where(p => p.Contains('/')).Select(p => new FileEntry(p[..p.IndexOf('/')], true)).Distinct()
            // O git também lista os que foram apagados do disco.
            .Concat(paths.Where(p => !p.Contains('/')).Distinct().Where(p => File.Exists(Path.Combine(place.Folder, prefix + p))).Select(p => new FileEntry(p, false)))
            .ToList();
        var visible = names.Where(e => !IsSecret(prefix + e.Name) && !ThroughLink(place.Folder, prefix + e.Name))
            .OrderByDescending(e => e.IsFolder).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new FolderContent(visible.Take(MaxListed).ToList(), names.Count - visible.Count, visible.Count > MaxListed);
    }

    public static async Task<FileText> Read(Place place, string path)
    {
        CheckPath(path);
        await CheckRepository(place.Folder);
        return await Read(place, path, "--cached", "--others");
    }

    private static async Task<FileText> Read(Place place, string path, params string[] which)
    {
        // Só o que o git mostra: assim um ficheiro ignorado não se lê, mesmo sabendo o nome.
        var known = await Paths(place.Folder, ["ls-files", "-z", .. which, "--exclude-standard", "--", Literal(path)]);
        var file = new FileInfo(Path.Combine(place.Folder, path));
        if (!known.Contains(path) || !file.Exists || ThroughLink(place.Folder, path)) throw new CommandException(ErrorCodes.FileNotFound);
        if (file.Length > MaxBytes) return new FileText(null, FileProblem.TooLarge);
        try
        {
            // O agente pode estar a escrever nele.
            await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[MaxBytes];
            var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false);
            // A mesma regra do git, excepto UTF-16, que tem zeros e é texto.
            var isUtf16 = length >= 2 && (bytes[0], bytes[1]) is (0xFF, 0xFE) or (0xFE, 0xFF);
            if (!isUtf16 && bytes.AsSpan(0, Math.Min(length, BinaryProbe)).Contains((byte)0)) return new FileText(null, FileProblem.Binary);
            using var reader = new StreamReader(new MemoryStream(bytes, 0, length), Encoding.UTF8);
            return new FileText(await reader.ReadToEndAsync());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new CommandException(ErrorCodes.FileNotFound);
        }
    }

    // ---------------------------------------------------------------- segurança

    /// <summary>O caminho vem da interface: só relativo, com barras do git e sem sair da pasta. Um segredo é tratado como se não existisse.</summary>
    private static void CheckPath(string path)
    {
        if (path.Length > 1000 || path.IndexOfAny(['\\', ':', '\0']) >= 0 || path.Split('/').Any(part => part.Trim(' ', '.').Length == 0)) throw new CommandException(ErrorCodes.InvalidRequest);
        if (IsSecret(path)) throw new CommandException(ErrorCodes.FileNotFound);
    }

    /// <summary>Sem isto, o git tratava * e : como padrões.</summary>
    private static string Literal(string path) => $":(literal){path}";

    /// <summary>Alguma parte do caminho é uma ligação (symlink ou junction), que podia levar para fora do projecto.</summary>
    private static bool ThroughLink(string folder, string path)
    {
        var current = folder;
        foreach (var part in path.Split('/'))
        {
            current = Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget is not null) return true;
        }
        return false;
    }
}
