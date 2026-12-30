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
    public int UsagePollMilliseconds { get; set; } = 5000;
    /// <summary>Quantas sessões, das mais recentes, se mostram no Hub.</summary>
    public int SessionHistory { get; set; } = 50;

    /// <summary>Quantos agentes podem trabalhar ao mesmo tempo, enquanto não se escolher outro valor no Hub.</summary>
    public int AgentsPerPc { get; set; } = 3;
    public int AgentsPerProject { get; set; } = 2;
    /// <summary>Quantos dias uma task concluída fica no quadro.</summary>
    public int DoneDays { get; set; } = 7;
    /// <summary>Quantos dias de uso de tokens se guardam, incluindo hoje.</summary>
    public int UsageDays { get; set; } = 7;

    /// <summary>Quanto tempo se dá ao agente para parar, antes de lhe enviar uma mensagem.</summary>
    public int InterruptMilliseconds { get; set; } = 1500;

    /// <summary>Quantos passos pode ter um plano do gestor.</summary>
    public int PlanSteps { get; set; } = 10;
    /// <summary>Quantas vezes o gestor pode repetir um passo já acabado, por exemplo para corrigir o que a revisão encontrou.</summary>
    public int PlanRounds { get; set; } = 2;
    /// <summary>Quantas mensagens pode enviar ao agente de um passo, contando as anteriores.</summary>
    public int PlanMessages { get; set; } = 10;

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
    public string ChoicesFile => Path.Combine(ResolvedStateDir, "choices.json");
    public string LimitsFile => Path.Combine(ResolvedStateDir, "limits.json");
    public string BoardFile => Path.Combine(ResolvedStateDir, "board.json");
    public string PlansFile => Path.Combine(ResolvedStateDir, "plans.json");
    public string UsageFile => Path.Combine(ResolvedStateDir, "usage.json");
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
