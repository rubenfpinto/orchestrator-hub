using System.Text.Json;
using Orchestrator.Contracts;
using Orchestrator.Runner.Hosting;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner.Sessions;

/// <summary>Quantos agentes podem trabalhar ao mesmo tempo neste PC e em cada projecto. O limite por conta é do Hub, que vê todos os PCs.</summary>
public sealed class AgentLimits(RunnerOptions options)
{
    private sealed record Saved(int? Pc, Dictionary<string, int> Projects);

    private readonly Lock _lock = new();
    private Saved? _saved;

    public int Pc
    {
        get { lock (_lock) return Read().Pc ?? options.AgentsPerPc; }
    }

    public int Project(string projectId)
    {
        lock (_lock) return Read().Projects.GetValueOrDefault(projectId, options.AgentsPerProject);
    }

    /// <param name="projectId">Null = o do PC.</param>
    public int Set(string? projectId, int max)
    {
        if (max is < 1 or > Limits.Highest) throw new CommandException(ErrorCodes.InvalidRequest);
        lock (_lock)
        {
            var current = Read();
            var next = projectId is null ? current with { Pc = max } : current with { Projects = new(current.Projects) { [projectId] = max } };
            HostFiles.WriteWhole(options.LimitsFile, JsonSerializer.Serialize(next));
            _saved = next;
        }
        return max;
    }

    /// <summary>Um ficheiro estragado não pode deixar o PC sem limites: valem os predefinidos.</summary>
    private Saved Read()
    {
        if (_saved is not null) return _saved;
        try
        {
            if (File.Exists(options.LimitsFile) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(options.LimitsFile)) is { Projects: not null } saved) return _saved = saved;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
        }
        return _saved = new Saved(null, []);
    }
}
