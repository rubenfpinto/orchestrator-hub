using System.Text.Json;
using Orchestrator.Contracts;
using Orchestrator.Runner.Hosting;

namespace Orchestrator.Runner.Sessions;

/// <summary>Com que agente se lançou cada task da última vez, para o formulário já vir preenchido em qualquer browser.</summary>
public sealed class TaskChoices(RunnerOptions options)
{
    /// <summary>Em vez do ficheiro da task: a revisão usa o mesmo agente em todas as tasks do projecto.</summary>
    public const string Review = "?review";

    private readonly Lock _lock = new();

    private static string Key(string projectId, string taskFile) => $"{projectId}/{taskFile}";

    public TaskChoice? Get(string projectId, string taskFile)
    {
        lock (_lock) return Read().GetValueOrDefault(Key(projectId, taskFile));
    }

    public void Set(string projectId, string taskFile, TaskChoice choice)
    {
        lock (_lock)
        {
            var all = Read();
            all[Key(projectId, taskFile)] = choice;
            HostFiles.WriteWhole(options.ChoicesFile, JsonSerializer.Serialize(all));
        }
    }

    private Dictionary<string, TaskChoice> Read()
    {
        try
        {
            return File.Exists(options.ChoicesFile) ? JsonSerializer.Deserialize<Dictionary<string, TaskChoice>>(File.ReadAllText(options.ChoicesFile)) ?? [] : [];
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            // É só uma comodidade: não pode impedir de ver nem de lançar uma task.
            return [];
        }
    }
}
