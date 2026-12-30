using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Orchestrator.Contracts;

namespace Orchestrator.Runner.Workspace;

/// <summary>Uma cópia isolada (git worktree) no PC. Os caminhos não saem daqui; o Hub só recebe os branches.</summary>
/// <param name="Folder">A pasta do projecto dentro da cópia (o projecto pode ser uma subpasta do repositório).</param>
/// <param name="Base">Commit de onde a cópia partiu.</param>
public sealed record CopyLocation(string RepoPath, string Path, string Folder, string Branch, string BaseBranch, string Base);

public static partial class IsolatedCopies
{
    private const string BranchPrefix = "orch/";
    private const int MaxSlug = 50;
    /// <summary>Para a interface; quem quiser ver tudo usa o git.</summary>
    private const int MaxListed = 200;

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    public static string Slug(string label)
    {
        var letters = label.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);
        var name = string.Concat(letters).ToLowerInvariant();
        if (name.EndsWith(".md")) name = name[..^3];
        var slug = NotSlug().Replace(name, "-").Trim('-');
        if (slug.Length > MaxSlug) slug = slug[..MaxSlug].TrimEnd('-');
        return slug.Length > 0 ? slug : "session";
    }

    public static async Task<bool> BranchExists(string repository, string branch) =>
        (await Git.Run(repository, "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}")).Ok;

    private static async Task<string> FreeName(string repository, string root, string label)
    {
        var slug = Slug(label);
        var name = slug;
        for (var n = 2; await BranchExists(repository, BranchPrefix + name) || Directory.Exists(Path.Combine(root, name)); n++) name = $"{slug}-{n}";
        return name;
    }

    public static async Task<string> FreeBranch(string repository, string root, string label) => BranchPrefix + await FreeName(repository, root, label);

    /// <summary>A cópia que o Create ia criar agora.</summary>
    public static async Task<IsolatedCopy> Preview(string repository, string root, string label)
    {
        var baseBranch = await Git.Branch(repository) ?? throw new CommandException(ErrorCodes.NotOnABranch);
        return new IsolatedCopy(BranchPrefix + await FreeName(repository, root, label), baseBranch);
    }

    /// <summary>Cria uma cópia num branch novo, a partir do último commit do repositório principal.</summary>
    /// <param name="required">Ficheiro de que o agente precisa: tem de estar commitado, senão não existe na cópia.</param>
    public static async Task<CopyLocation> Create(string repository, string root, string label, string? required)
    {
        var inside = await Git.Run(repository, "rev-parse", "--show-prefix");
        if (!inside.Ok) throw new CommandException(ErrorCodes.NotARepository);
        var baseBranch = await Git.Branch(repository) ?? throw new CommandException(ErrorCodes.NotOnABranch);
        var head = await Git.Run(repository, "rev-parse", "--verify", "--quiet", "HEAD");
        if (!head.Ok) throw new CommandException(ErrorCodes.NotOnABranch);
        if (required is not null && !((await Git.Run(repository, "cat-file", "-e", $"HEAD:./{required}")).Ok && (await Git.Run(repository, "diff", "--quiet", "HEAD", "--", required)).Ok))
            throw new CommandException(ErrorCodes.TaskNotCommitted);

        var name = await FreeName(repository, root, label);
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(root);
        await Git.Check(repository, "worktree", "add", "-b", BranchPrefix + name, path, head.Text);
        return new CopyLocation(repository, path, Path.GetFullPath(Path.Combine(path, inside.Text)), BranchPrefix + name, baseBranch, head.Text);
    }

    private sealed record Pending(IReadOnlyList<string> Commits, IReadOnlyList<string> Uncommitted, bool Exists, string Target);

    private static async Task<Pending> Inspect(CopyLocation copy)
    {
        var hasFolder = Directory.Exists(copy.Path);
        var hasBranch = await BranchExists(copy.RepoPath, copy.Branch);
        // Se o branch de destino já não existir, compara com o ponto de partida: nada se perde por engano.
        var target = await BranchExists(copy.RepoPath, copy.BaseBranch) ? copy.BaseBranch : copy.Base;
        var commits = hasBranch ? (await Git.Check(copy.RepoPath, "log", "--oneline", "--no-decorate", $"{target}..{copy.Branch}")).Lines : [];
        var uncommitted = hasFolder ? (await Git.Check(copy.Path, "status", "--porcelain")).Lines : [];
        return new Pending(commits, uncommitted, hasFolder && hasBranch, target);
    }

    public static async Task<CopyDetail> Detail(CopyLocation copy, string? mainBusy)
    {
        var pending = await Inspect(copy);
        var files = pending.Commits.Count > 0
            ? (await Git.Check(copy.RepoPath, "diff", "--name-status", $"{pending.Target}...{copy.Branch}")).Lines
            : [];
        return new CopyDetail(pending.Exists, Limit(pending.Commits), Limit(files), Limit(pending.Uncommitted),
            await Git.Branch(copy.RepoPath), await HasChanges(copy.RepoPath), mainBusy);
    }

    private static List<string> Limit(IReadOnlyList<string> lines) =>
        lines.Count > MaxListed ? [.. lines.Take(MaxListed), $"… +{lines.Count - MaxListed}"] : [.. lines];

    /// <summary>Alterações que um merge podia estragar. Um merge do utilizador a meio também conta.</summary>
    private static async Task<bool> HasChanges(string repository) =>
        (await Git.Check(repository, "status", "--porcelain", "--untracked-files=no")).Lines.Count > 0
        || (await Git.Run(repository, "rev-parse", "--verify", "--quiet", "MERGE_HEAD")).Ok;

    /// <summary>Merge no repositório principal. Se não der, desfaz tudo e o repositório fica como estava.</summary>
    public static async Task Merge(CopyLocation copy)
    {
        if (!await BranchExists(copy.RepoPath, copy.Branch)) throw new CommandException(ErrorCodes.CopyNotFound);
        if (await Git.Branch(copy.RepoPath) != copy.BaseBranch) throw new CommandException(ErrorCodes.MainOnAnotherBranch, copy.BaseBranch);
        if (await HasChanges(copy.RepoPath)) throw new CommandException(ErrorCodes.MainHasChanges);
        GitResult merge;
        try
        {
            merge = await Git.Run(copy.RepoPath, "merge", "--no-ff", "--no-edit", copy.Branch);
        }
        catch (GitException)
        {
            await Git.Run(copy.RepoPath, "merge", "--abort");
            throw;
        }
        if (merge.Ok) return;
        var conflicts = (await Git.Run(copy.RepoPath, "diff", "--name-only", "--diff-filter=U")).Lines;
        await Git.Run(copy.RepoPath, "merge", "--abort");
        // Sem conflitos: por exemplo, um ficheiro novo ainda fora do git que o merge ia substituir, ou um hook que recusou.
        throw new CommandException(conflicts.Count > 0 ? ErrorCodes.MergeConflict : ErrorCodes.MergeFailed);
    }

    /// <summary>Apaga a cópia e o branch. Sem force, recusa se houver trabalho que se perdia.</summary>
    public static async Task Remove(CopyLocation copy, bool force)
    {
        if (!force)
        {
            var pending = await Inspect(copy);
            if (pending.Commits.Count > 0 || pending.Uncommitted.Count > 0) throw new CommandException(ErrorCodes.CopyHasWork);
        }
        if (Directory.Exists(copy.Path)) await Git.Check(copy.RepoPath, ["worktree", "remove", .. force ? ["--force"] : Array.Empty<string>(), copy.Path]);
        await Git.Run(copy.RepoPath, "worktree", "prune");
        // -D: o git compara com o branch em que o repositório está agora, que pode não ser o de destino. A verificação é a de cima.
        if (await BranchExists(copy.RepoPath, copy.Branch)) await Git.Check(copy.RepoPath, "branch", "-D", copy.Branch);
    }
}
