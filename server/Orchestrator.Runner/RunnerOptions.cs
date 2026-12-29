using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Orchestrator.Runner;

/// <summary>Secção "Runner" do appsettings.json.</summary>
public sealed class RunnerOptions
{
    public const string Section = "Runner";

    /// <summary>Pasta com settings.json, agents.json, global/ e projects/ (os dados locais do Orchestrator).</summary>
    public string DataRoot { get; set; } = "";
    /// <summary>Emparelhamento e sessões deste runner. Vazio = %LOCALAPPDATA%\Orchestrator\Runner.</summary>
    public string StateDir { get; set; } = "";
    public int SnapshotSeconds { get; set; } = 15;
    public int ActivityPollMilliseconds { get; set; } = 1000;
    /// <summary>Quantas sessões, das mais recentes, se mostram no Hub.</summary>
    public int SessionHistory { get; set; } = 50;

    /// <summary>Nome da tarefa agendada que arranca o runner com o Windows.</summary>
    public string TaskName { get; set; } = "Orchestrator Runner";
    public long LogMaxBytes { get; set; } = 5 * 1024 * 1024;

    public string ResolvedStateDir => StateDir.Length > 0
        ? Path.GetFullPath(StateDir)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Orchestrator", "Runner");

    /// <summary>Definições deste PC, com o mesmo formato do appsettings.json.</summary>
    public string SettingsFile => Path.Combine(ResolvedStateDir, "settings.json");
    public string LogFile => Path.Combine(ResolvedStateDir, "runner.log");
    public string LockFile => Path.Combine(ResolvedStateDir, "runner.lock");
    public string SessionsDir => Path.Combine(ResolvedStateDir, "sessions");
}

/// <summary>Ligação ao Hub, criada pelo comando "pair".</summary>
public sealed record Pairing(string HubUrl, string TeamId, string Token);

/// <summary>Guarda o emparelhamento cifrado com a conta Windows actual (DPAPI): copiado para outro PC não serve.</summary>
public sealed class PairingStore(RunnerOptions options)
{
    private string FilePath => Path.Combine(options.ResolvedStateDir, "pairing.bin");

    public Pairing? Load()
    {
        if (!File.Exists(FilePath)) return null;
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<Pairing>(bytes);
    }

    public void Save(Pairing pairing)
    {
        Directory.CreateDirectory(options.ResolvedStateDir);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(pairing));
        File.WriteAllBytes(FilePath, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
    }
}
