using System.Text.Json;
using Orchestrator.Contracts;
using Orchestrator.Runner.Hosting;

namespace Orchestrator.Runner.Sessions;

/// <summary>
/// O quadro de cada projecto. Fica no PC, ao lado dos branches de que depende, para avançar mesmo sem ninguém a ver;
/// nunca no repositório.
/// </summary>
public sealed class TaskBoard(RunnerOptions options)
{
    /// <param name="Bases">De que branch partiu o de cada task.</param>
    private sealed record Saved(List<BoardCard> Cards, Dictionary<string, string> Bases);

    private readonly Lock _lock = new();
    private Dictionary<string, Saved>? _projects;

    public event Action? Changed;

    public IReadOnlyList<BoardCard> Cards(string projectId)
    {
        lock (_lock) return Read().GetValueOrDefault(projectId)?.Cards.ToList() ?? [];
    }

    public IReadOnlyList<string> Projects()
    {
        lock (_lock) return Read().Keys.ToList();
    }

    public BoardCard? Card(string projectId, string? file) => Cards(projectId).FirstOrDefault(c => c.File == file);

    public string? BaseOf(string projectId, string branch)
    {
        lock (_lock) return Read().GetValueOrDefault(projectId)?.Bases.GetValueOrDefault(branch);
    }

    public void Set(string projectId, BoardCard card) => Change(projectId, saved =>
    {
        var index = saved.Cards.FindIndex(c => c.File == card.File);
        if (index >= 0) saved.Cards[index] = card;
        else saved.Cards.Add(card);
        if (card is { Branch: { } branch, BaseBranch: { } origin }) saved.Bases[branch] = origin;
    });

    public void Remove(string projectId, string file) => Change(projectId, saved => saved.Cards.RemoveAll(c => c.File == file));

    private void Change(string projectId, Action<Saved> change)
    {
        lock (_lock)
        {
            var projects = Read();
            if (!projects.TryGetValue(projectId, out var saved)) projects[projectId] = saved = new Saved([], []);
            change(saved);
            HostFiles.WriteWhole(options.BoardFile, JsonSerializer.Serialize(projects));
        }
        Changed?.Invoke();
    }

    private Dictionary<string, Saved> Read()
    {
        if (_projects is not null) return _projects;
        try
        {
            if (File.Exists(options.BoardFile)) return _projects = JsonSerializer.Deserialize<Dictionary<string, Saved>>(File.ReadAllText(options.BoardFile)) ?? [];
        }
        catch (JsonException)
        {
            // Fica uma cópia para se perceber o que aconteceu; os branches continuam todos no git.
            File.Copy(options.BoardFile, options.BoardFile + ".damaged", true);
        }
        return _projects = [];
    }
}
