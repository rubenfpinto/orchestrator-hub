using Orchestrator.Contracts;

namespace Orchestrator.Runner.Workspace;

/// <summary>O branch de cada task, na pasta do projecto. Nada aqui faz push nem deita fora trabalho por commitar.</summary>
public static class TaskBranches
{
    private static async Task<bool> IsRepository(string folder) => (await Git.Run(folder, "rev-parse", "--git-dir")).Ok;

    /// <summary>
    /// Alterações por commitar no repositório, sem contar o ficheiro da task: é normal ele ainda não estar commitado,
    /// e acompanha o trabalho.
    /// </summary>
    /// <param name="planned">Outras tasks acabadas de escrever pelo plano do gestor, que também não contam. O mesmo nos seguintes.</param>
    private static async Task<bool> HasChanges(string folder, string taskPath, IReadOnlyList<string> planned)
    {
        var prefix = (await Git.Check(folder, "rev-parse", "--show-prefix")).Text;
        var own = planned.Append(taskPath).Select(p => prefix + p).ToHashSet();
        var status = (await Git.Check(folder, "status", "--porcelain", "-z", "--no-renames", "--untracked-files=all")).Output;
        return status.Split('\0', StringSplitOptions.RemoveEmptyEntries).Any(line => line.Length > 3 && !own.Contains(line[3..]))
            || (await Git.Run(folder, "rev-parse", "--verify", "--quiet", "MERGE_HEAD")).Ok;
    }

    private static async Task Switch(string folder, params string[] arguments)
    {
        // Só falha se o ficheiro da task, por commitar, for diferente no outro branch.
        if (!(await Git.Run(folder, ["switch", .. arguments])).Ok) throw new CommandException(ErrorCodes.FolderHasChanges);
    }

    /// <summary>O branch que o Prepare ia usar. Null = o projecto não está no git.</summary>
    /// <param name="existing">O branch que a task já tinha.</param>
    /// <param name="baseOf">De que branch partiu um branch de outra task; null se não for de uma task.</param>
    public static async Task<TaskBranch?> Plan(string folder, string copies, string taskFile, TaskBranch? existing, Func<string, string?> baseOf)
    {
        if (!await IsRepository(folder)) return null;
        var current = await Git.Branch(folder) ?? throw new CommandException(ErrorCodes.NotOnABranch);
        if (!(await Git.Run(folder, "rev-parse", "--verify", "--quiet", "HEAD")).Ok) throw new CommandException(ErrorCodes.NotOnABranch);
        if (existing is not null && await IsolatedCopies.BranchExists(folder, existing.Name)) return existing;
        var origin = baseOf(current) is { } known && await IsolatedCopies.BranchExists(folder, known) ? known : current;
        return new TaskBranch(await IsolatedCopies.FreeBranch(folder, copies, taskFile), origin);
    }

    /// <summary>Deixa a pasta no branch da task, criando-o se for preciso.</summary>
    /// <param name="taskPath">O ficheiro da task, relativo à pasta do projecto.</param>
    public static async Task Prepare(string folder, TaskBranch branch, string taskPath, IReadOnlyList<string> planned)
    {
        var current = await Git.Branch(folder);
        if (current == branch.Name) return;
        if (await HasChanges(folder, taskPath, planned)) throw new CommandException(ErrorCodes.FolderHasChanges);
        var exists = await IsolatedCopies.BranchExists(folder, branch.Name);
        if (exists) await Switch(folder, branch.Name);
        else await Switch(folder, "-c", branch.Name, branch.Base!);
        if (File.Exists(Path.Combine(folder, taskPath))) return;
        // A task só existe no branch em que se estava.
        await Switch(folder, current!);
        if (!exists) await Git.Run(folder, "branch", "-D", branch.Name);
        throw new CommandException(ErrorCodes.TaskNotFound, taskPath);
    }

    /// <summary>Tudo commitado, e com trabalho para mostrar.</summary>
    public static async Task<bool> IsFinished(string folder, TaskBranch branch, string taskPath, IReadOnlyList<string> planned) =>
        await Git.Branch(folder) == branch.Name && !await HasChanges(folder, taskPath, planned)
        && (await Git.Run(folder, "rev-list", "--count", $"{branch.Base}..{branch.Name}")) is { Ok: true, Text: not "0" };

    /// <summary>
    /// Integra o branch no de origem e apaga o ficheiro da task, num só commit. Se não der, a pasta volta ao branch da
    /// task, como estava.
    /// </summary>
    public static async Task Integrate(string folder, TaskBranch branch, string taskPath, IReadOnlyList<string> planned, string message)
    {
        // Já foi integrado e apagado à mão: só falta o ficheiro da task.
        if (!await IsolatedCopies.BranchExists(folder, branch.Name))
        {
            await DeleteTask(folder, taskPath, message);
            return;
        }
        if (await HasChanges(folder, taskPath, planned)) throw new CommandException(ErrorCodes.FolderHasChanges);
        // O ficheiro vai ser apagado: o que lá estiver por commitar não pode impedir a mudança de branch.
        if ((await Git.Run(folder, "cat-file", "-e", $"HEAD:./{taskPath}")).Ok) await Git.Check(folder, "restore", "--source=HEAD", "--staged", "--worktree", "--", taskPath);
        var previous = await Git.Branch(folder) ?? throw new CommandException(ErrorCodes.NotOnABranch);
        if (previous != branch.Base) await Switch(folder, branch.Base!);
        try
        {
            var merge = await Git.Run(folder, "merge", "--no-ff", "--no-commit", branch.Name);
            if (!merge.Ok)
            {
                var conflicts = (await Git.Run(folder, "diff", "--name-only", "--diff-filter=U")).Lines.Count > 0;
                throw new CommandException(conflicts ? ErrorCodes.TaskConflict : ErrorCodes.TaskMergeFailed);
            }
            await Git.Check(folder, "rm", "-f", "--quiet", "--ignore-unmatch", "--", taskPath);
            var pending = (await Git.Run(folder, "rev-parse", "--verify", "--quiet", "MERGE_HEAD")).Ok || !(await Git.Run(folder, "diff", "--cached", "--quiet")).Ok;
            if (pending && !(await Git.Run(folder, "commit", "-m", message)).Ok) throw new CommandException(ErrorCodes.TaskMergeFailed);
        }
        catch
        {
            // Antes do merge não havia nada por commitar, por isso isto só desfaz o que o merge fez.
            if (!(await Git.Run(folder, "merge", "--abort")).Ok) await Git.Run(folder, "reset", "--merge");
            if (previous != branch.Base) await Git.Run(folder, "switch", previous);
            throw;
        }
        DeleteFile(folder, taskPath);
        // -d: o git recusa se ainda faltar integrar alguma coisa.
        await Git.Run(folder, "branch", "-d", branch.Name);
    }

    /// <summary>Apaga só o ficheiro da task, sem tocar no que outros agentes tenham por commitar.</summary>
    public static async Task DeleteTask(string folder, string taskPath, string message)
    {
        var tracked = await IsRepository(folder) && (await Git.Run(folder, "cat-file", "-e", $"HEAD:./{taskPath}")).Ok;
        DeleteFile(folder, taskPath);
        if (tracked && !(await Git.Run(folder, "commit", "-m", message, "--", taskPath)).Ok) throw new CommandException(ErrorCodes.TaskMergeFailed);
    }

    /// <summary>Com a última task, o git já apagou também a pasta.</summary>
    private static void DeleteFile(string folder, string taskPath)
    {
        var path = Path.Combine(folder, taskPath);
        if (File.Exists(path)) File.Delete(path);
    }
}
