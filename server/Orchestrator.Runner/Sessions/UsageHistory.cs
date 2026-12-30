using System.Text.Json;
using Orchestrator.Contracts;
using Orchestrator.Runner.Hosting;

namespace Orchestrator.Runner.Sessions;

/// <summary>Os tokens dos últimos dias. Só os totais: as conversas ficam onde o agente as guarda.</summary>
public sealed class UsageHistory(RunnerOptions options)
{
    private readonly Lock _lock = new();
    private List<DailyUsage>? _days;
    private string? _lastSaved;

    /// <summary>Os dias anteriores a hoje, do mais recente para o mais antigo.</summary>
    public IReadOnlyList<DailyUsage> Before(DateOnly today)
    {
        lock (_lock) return Read().Where(d => d.Day < today && d.Day > today.AddDays(-options.UsageDays)).OrderByDescending(d => d.Day).ToList();
    }

    public void Save(DailyUsage usage)
    {
        lock (_lock)
        {
            var json = JsonSerializer.Serialize(usage);
            if (json == _lastSaved) return;
            _days = Read().Where(d => d.Day != usage.Day && d.Day > usage.Day.AddDays(-options.UsageDays)).Append(usage).ToList();
            HostFiles.WriteWhole(options.UsageFile, JsonSerializer.Serialize(_days));
            _lastSaved = json;
        }
    }

    private List<DailyUsage> Read()
    {
        if (_days is not null) return _days;
        try
        {
            if (File.Exists(options.UsageFile)) return _days = JsonSerializer.Deserialize<List<DailyUsage>>(File.ReadAllText(options.UsageFile)) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
        }
        return _days = [];
    }
}
