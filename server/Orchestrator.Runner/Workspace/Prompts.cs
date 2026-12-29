using System.Text.RegularExpressions;
using Orchestrator.Contracts;

namespace Orchestrator.Runner.Workspace;

public sealed record FirstMessageInput(
    SessionKind Kind,
    string DocsDir,
    bool HasContext,
    string? TaskFile,
    string? TaskTitle,
    string? InstructionsFile,
    IReadOnlyList<string> SharedWith);

/// <summary>Instruções enviadas aos agentes, montadas a partir de global/ e projects/ (os mesmos ficheiros da versão 1).</summary>
public sealed partial class Prompts(LocalData data)
{
    [GeneratedRegex(@"^(stacks|topics)/[\p{L}\p{N} ._-]+$")]
    private static partial Regex Category();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public string BuildSystemPrompt(ProjectDefinition project, SessionKind kind, string docsDir)
    {
        var sections = new List<string?>
        {
            Read("core.md"),
            DocumentsSection(docsDir),
        };
        foreach (var category in project.DefaultCategories.Where(c => Category().IsMatch(c))) sections.Add(Read(category + ".md"));
        if (LocalData.ReadText(Path.Combine(data.ProjectDir(project.Id), "rules.md"))?.Trim() is { Length: > 0 } rules)
            sections.Add("# Rules for this project\n\n" + rules);
        if (kind == SessionKind.Detail) sections.Add(Read("modes/detail.md"));
        sections.Add(Read("modes/task-template.md"));
        return string.Join("\n\n---\n\n", sections.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    private string? Read(string relative) => LocalData.ReadText(Path.Combine(data.GlobalDir, relative))?.Trim();

    private static string DocumentsSection(string docsDir)
    {
        var where = docsDir.Length > 0 ? $"in `{docsDir}/`" : "at the repository root";
        return "# Documents of this repository\n\n" +
            $"In this repository, `CONTEXT.md`, `ROADMAP.md` and the `tasks/` folder are kept {where}. " +
            "Whenever these instructions refer to them, that is the folder where they are found or created. `README.md` always stays at the root.";
    }

    /// <summary>Uma só linha e curta: manda ler os ficheiros em vez de os colar, por causa do limite da linha de comandos.</summary>
    public static string BuildFirstMessage(FirstMessageInput input)
    {
        string InDocs(string relative) => input.DocsDir.Length > 0 ? $"{input.DocsDir}/{relative}" : relative;
        var context = InDocs("CONTEXT.md");
        var task = InDocs($"tasks/{input.TaskFile}");
        var parts = new List<string>();

        if (input.InstructionsFile is not null)
            parts.Add($"First, read the file {input.InstructionsFile} and follow it as rules for the whole session (these are the user's instructions for agents; do not copy them into the repository).");

        if (input.SharedWith.Count > 0)
            parts.Add($"Warning: another agent is working at the same time in this same folder and branch ({string.Join("; ", input.SharedWith)}). " +
                "Do not touch that agent's work; re-read a file before editing it; if a commit is requested, stage only the files changed in this session (no git add -A or git add .); " +
                "do not use git checkout, reset or stash, and do not switch branches.");

        parts.Add(input.Kind switch
        {
            SessionKind.Detail => $"Detail mode: detail the task {task} of this repository, following the instructions of the \"detail\" mode. Do not change code.",
            SessionKind.Task => $"Carry out the task \"{Spaces().Replace(input.TaskTitle ?? "", " ").Trim()}\" of this repository. " +
                (input.HasContext ? $"Read {context} first and then {task}" : $"Read {task} (this repository has no CONTEXT.md yet)") + ", and follow what it states.",
            _ => input.HasContext
                ? $"Read {context} of this repository and summarise the state of the project in a few lines. Then wait for instructions."
                : "This repository has no CONTEXT.md yet. Look through its structure and summarise in a few lines what it is. Then wait for instructions.",
        });
        return string.Join(" ", parts);
    }
}
