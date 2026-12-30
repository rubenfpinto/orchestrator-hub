using System.Text.Json;
using Orchestrator.Contracts;
using Orchestrator.Runner.Hosting;

namespace Orchestrator.Runner.Sessions;

/// <summary>Uma task que ainda não existe, tal como foi mostrada a quem aprova.</summary>
public sealed record NewTask(string Title, string Type, string Priority, string Text);

/// <param name="Of">De uma revisão de uma task nova: o passo que a faz.</param>
/// <param name="Starts">Quantas vezes foi lançado.</param>
/// <param name="Rounds">Quantas vezes voltou ao trabalho depois de acabar.</param>
public sealed record StoredStep(PlanStep Info, NewTask? Task = null, int? Of = null, int Starts = 0, int Rounds = 0, int Messages = 0);

public sealed record StoredPlan(string Id, PlanStatus Status, string Summary, IReadOnlyList<StoredStep> Steps, DateTimeOffset At, string? Integrate = null)
{
    public ManagerPlan Info => new(Id, Status, Summary, Steps.Select(s => s.Info).ToList(), At, Integrate);

    public StoredPlan With(StoredStep step) => this with { Steps = Steps.Select(s => s.Info.Number == step.Info.Number ? step : s).ToList() };
}

/// <param name="Created">Tasks escritas pelos planos: por commitar, não contam como alterações do utilizador.</param>
/// <param name="Notices">O que falta dizer ao gestor.</param>
public sealed record ProjectPlans(StoredPlan? Plan, IReadOnlyList<string> Created, IReadOnlyList<string> Notices)
{
    public static readonly ProjectPlans Empty = new(null, [], []);

    public ProjectPlans Tell(string notice) => this with { Notices = [.. Notices, notice] };
}

/// <summary>O plano do gestor de cada projecto. Fica no PC, como o quadro, para continuar depois de um reinício.</summary>
public sealed class ManagerPlans(RunnerOptions options)
{
    private readonly Lock _lock = new();
    private Dictionary<string, ProjectPlans>? _projects;

    public event Action? Changed;

    public IReadOnlyList<string> Projects()
    {
        lock (_lock) return Read().Keys.ToList();
    }

    public ProjectPlans Get(string projectId)
    {
        lock (_lock) return Read().GetValueOrDefault(projectId) ?? ProjectPlans.Empty;
    }

    /// <summary>A mudança vê sempre o estado mais recente, e pode recusar com uma excepção.</summary>
    public ProjectPlans Change(string projectId, Func<ProjectPlans, ProjectPlans> change)
    {
        ProjectPlans next;
        lock (_lock)
        {
            var projects = Read();
            var current = projects.GetValueOrDefault(projectId) ?? ProjectPlans.Empty;
            next = change(current);
            if (ReferenceEquals(next, current)) return next;
            projects[projectId] = next;
            HostFiles.WriteWhole(options.PlansFile, JsonSerializer.Serialize(projects));
        }
        Changed?.Invoke();
        return next;
    }

    private Dictionary<string, ProjectPlans> Read()
    {
        if (_projects is not null) return _projects;
        try
        {
            if (File.Exists(options.PlansFile)) return _projects = JsonSerializer.Deserialize<Dictionary<string, ProjectPlans>>(File.ReadAllText(options.PlansFile)) ?? [];
        }
        catch (JsonException)
        {
            // Sem plano nada arranca: o gestor tem de propor outro.
            File.Copy(options.PlansFile, options.PlansFile + ".damaged", true);
        }
        return _projects = [];
    }
}
