using System.Security.Cryptography;
using System.Text;

namespace Orchestrator.Hub;

/// <summary>Secção "Hub" do appsettings.json.</summary>
public sealed class HubOptions
{
    public const string Section = "Hub";

    /// <summary>Base de dados, chaves de sessão e chaves VAPID. Relativa à pasta da aplicação.</summary>
    public string DataDir { get; set; } = "data";
    public int PairingCodeMinutes { get; set; } = 10;
    public int CommandTimeoutSeconds { get; set; } = 30;
    /// <summary>Quantos agentes podem trabalhar ao mesmo tempo com uma conta, somando todos os PCs, enquanto não se escolher outro valor.</summary>
    public int AgentsPerAccount { get; set; } = 4;
    public int LoginDays { get; set; } = 30;
    /// <summary>Tentativas por minuto e por endereço nas rotas de login, configuração e emparelhamento.</summary>
    public int AuthAttemptsPerMinute { get; set; } = 10;
    /// <summary>Contacto (mailto: ou https:) que o protocolo Web Push envia aos serviços de notificações.</summary>
    public string PushSubject { get; set; } = "https://localhost";
}

public static class Secrets
{
    // Sem caracteres que se confundem ao ler (0/O, 1/I/L).
    private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public static string NewCode(int length) => RandomNumberGenerator.GetString(Alphabet, length);

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static bool Matches(string value, string hash) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(value)), Encoding.ASCII.GetBytes(hash));

    public static string NormalizeCode(string? code) => (code ?? "").Trim().Replace("-", "").Replace(" ", "").ToUpperInvariant();
}
