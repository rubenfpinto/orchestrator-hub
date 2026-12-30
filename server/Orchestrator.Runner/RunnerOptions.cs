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
    /// <summary>Emparelhamento e sessões deste runner. Vazio = %LOCALAPPDATA%\Orchestrator\Runner,
    /// ~/.local/share/Orchestrator/Runner em Linux e ~/Library/Application Support/Orchestrator/Runner em macOS.</summary>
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

    /// <summary>Nome do que arranca o runner no login: a tarefa agendada, a unidade do systemd ou o agente do launchd.</summary>
    public string TaskName { get; set; } = "Orchestrator Runner";
    public long LogMaxBytes { get; set; } = 5 * 1024 * 1024;

    public string ResolvedStateDir => StateDir.Length > 0
        ? Path.GetFullPath(StateDir)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Orchestrator", "Runner");

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>Tem conversas e a ligação ao Hub: fora de Windows, só o dono lá entra. Em Windows, a pasta já é só do utilizador.</summary>
    public void CreateStateDir()
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(ResolvedStateDir);
        else
        {
            Directory.CreateDirectory(ResolvedStateDir, OwnerOnly);
            File.SetUnixFileMode(ResolvedStateDir, OwnerOnly);
        }
    }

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

/// <summary>
/// Guarda o emparelhamento. Em Windows fica cifrado com a conta actual (DPAPI): copiado para outro PC não serve.
/// Nos outros sistemas é um ficheiro que só o dono lê, como as chaves do SSH.
/// </summary>
public sealed class PairingStore(RunnerOptions options)
{
    private string FilePath => Path.Combine(options.ResolvedStateDir, "pairing.bin");

    public Pairing? Load()
    {
        if (!File.Exists(FilePath)) return null;
        var bytes = File.ReadAllBytes(FilePath);
        if (OperatingSystem.IsWindows()) bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<Pairing>(bytes);
    }

    public void Save(Pairing pairing)
    {
        options.CreateStateDir();
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(pairing));
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllBytes(FilePath, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
            return;
        }
        // As permissões só se aplicam a um ficheiro novo.
        File.Delete(FilePath);
        using var file = new FileStream(FilePath, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
        file.Write(bytes);
    }
}
