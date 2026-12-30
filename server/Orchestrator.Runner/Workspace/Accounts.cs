using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orchestrator.Contracts;
using Orchestrator.Runner.Terminal;

namespace Orchestrator.Runner.Workspace;

/// <summary>O que se soube de um perfil. O ID da organização e os modelos são para uso do runner.</summary>
public sealed record AccountDetails(AccountInfo Account, string? OrganizationId, IReadOnlyList<(string Id, string Name)> Models);

/// <summary>
/// A conta com que cada perfil está ligado, perguntada ao próprio agente. Para o Hub só saem o email, a organização
/// e o plano, nunca tokens; o motivo de uma falha fica no log do PC.
/// </summary>
public sealed class Accounts(LocalData data, ILogger<Accounts> log)
{
    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(5);
    /// <summary>Menos do que o Hub espera por um comando.</summary>
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromSeconds(1);

    private readonly ConcurrentDictionary<(string Agent, string Profile), (AccountDetails Details, DateTime At)> _cache = new();

    private readonly ConcurrentDictionary<(string Agent, string Profile), string> _keys = new();
    private const int KeyLength = 16;

    /// <summary>Sem os agentes que não sabem dizer a conta.</summary>
    public async Task<IReadOnlyList<AccountInfo>> List(bool refresh)
    {
        var checks =
            from agent in data.Agents()
            where (agent.Value.Args.Status is not null || agent.Value.Probe is not null) && CommandLine.IsInstalled(agent.Value.Command)
            from profile in agent.Value.Profiles
            select Get(agent.Key, agent.Value, profile.Key, profile.Value, refresh);
        return (await Task.WhenAll(checks)).Select(d => d.Account).ToList();
    }

    public Task<AccountDetails> Details(string agentId, string profileId)
    {
        var agent = data.Agent(agentId);
        var profile = agent.Profiles.GetValueOrDefault(profileId) ?? throw new CommandException(ErrorCodes.AgentNotFound, $"{agentId} / {profileId}");
        return Get(agentId, agent, profileId, profile, false);
    }

    /// <summary>Depois de um login a conta pode ser outra.</summary>
    public void Forget(string agent, string profile)
    {
        _cache.TryRemove((agent, profile), out _);
        _keys.TryRemove((agent, profile), out _);
    }

    /// <summary>
    /// Identifica a conta de um perfil, igual em todos os PCs onde ela é usada, sem dizer o email ao Hub. Se o agente
    /// não souber dizer a conta, identifica só o perfil deste PC.
    /// </summary>
    public async Task<string> Key(string agent, string profile)
    {
        if (_keys.TryGetValue((agent, profile), out var known)) return known;
        await Details(agent, profile);
        return KnownKey(agent, profile)!;
    }

    /// <summary>O mesmo sem perguntar nada ao agente; null = ainda não se perguntou.</summary>
    public string? KnownKey(string agent, string profile) =>
        _keys.GetValueOrDefault((agent, profile)) ?? (_cache.ContainsKey((agent, profile)) ? Hash($"{Environment.MachineName}|{agent}|{profile}") : null);

    /// <summary>Fica a saber que perfis partilham a mesma conta.</summary>
    public Task FindKeys() => Task.WhenAll(
        from agent in data.Agents()
        where CommandLine.IsInstalled(agent.Value.Command)
        from profile in agent.Value.Profiles
        select Get(agent.Key, agent.Value, profile.Key, profile.Value, false));

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToLowerInvariant())))[..KeyLength];

    private async Task<AccountDetails> Get(string agentId, AgentDefinition agent, string profileId, AgentProfile profile, bool refresh)
    {
        var key = (agentId, profileId);
        if (!refresh && _cache.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.At < CacheTime) return cached.Details;
        var account = new AccountDetails(new AccountInfo(agentId, profileId, null), null, []);
        if (agent.Args.Status is null && agent.Probe is null)
        {
            _cache[key] = (account, DateTime.UtcNow);
            return account;
        }
        try
        {
            account = agent.Args.Status is { } status ? await ReadStatus(account, agent, profile, status) : await Probe(account, agent, profile, agent.Probe!);
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException or OperationCanceledException or JsonException
            or InvalidOperationException or CommandException or ArgumentException or RegexMatchTimeoutException)
        {
            log.LogWarning("The account of {Agent}/{Profile} was not read: {Message}", agentId, profileId, e.Message);
        }
        _cache[key] = (account, DateTime.UtcNow);
        // O nome do programa e não o do agents.json, que pode ser outro em cada PC. Uma falha não faz esquecer a conta.
        if (account.Account.Email is { } email) _keys[key] = Hash($"{Path.GetFileNameWithoutExtension(agent.Command)}|{email}");
        return account;
    }

    private async Task<AccountDetails> ReadStatus(AccountDetails details, AgentDefinition agent, AgentProfile profile, List<List<string>> arguments)
    {
        // Sem login, o comando pode acabar com erro mas escreve o JSON na mesma.
        var (output, _) = await Run(agent, profile, CommandLine.Fill(arguments, new Dictionary<string, string?>()));
        using var json = JsonDocument.Parse(output);
        var root = json.RootElement;
        string? Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
        bool? loggedIn = root.TryGetProperty("loggedIn", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False ? flag.GetBoolean() : null;
        var account = details.Account with { LoggedIn = loggedIn, Email = Text("email"), Organization = Text("orgName"), Plan = Text("subscriptionType") };
        return details with { Account = account, OrganizationId = Text("orgId") };
    }

    private async Task<AccountDetails> Probe(AccountDetails details, AgentDefinition agent, AgentProfile profile, AgentProbe probe)
    {
        var (output, error) = await Run(agent, profile, probe.Args);
        var text = output + "\n" + error;
        if (string.IsNullOrWhiteSpace(text)) return details;
        if (probe.NotLoggedIn.Length > 0 && text.Contains(probe.NotLoggedIn)) return details with { Account = details.Account with { LoggedIn = false } };
        // Os modelos vêm em linhas "id<tab>nome".
        var models = output.Split('\n').Select(line => line.Split('\t', StringSplitOptions.TrimEntries))
            .Where(parts => parts.Length >= 2 && parts[0].Length > 0 && parts[1].Length > 0).Select(parts => (parts[0], parts[1])).ToList();
        return details with { Account = details.Account with { LoggedIn = true, Email = EmailFromLog(probe) }, Models = models };
    }

    /// <summary>O email que o agente escreveu no log dele. Se o formato mudar, aparece só que tem login.</summary>
    private static string? EmailFromLog(AgentProbe probe)
    {
        if (probe.EmailLog is null || probe.EmailPattern is null) return null;
        var file = Path.GetFullPath(probe.EmailLog, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (!File.Exists(file)) return null;
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return Regex.Matches(reader.ReadToEnd(), probe.EmailPattern, RegexOptions.None, PatternTimeout).LastOrDefault()?.Groups[1].Value is { Length: > 0 } email ? email : null;
    }

    private async Task<(string Output, string Error)> Run(AgentDefinition agent, AgentProfile profile, IReadOnlyList<string> arguments)
    {
        var (file, line) = CommandLine.Resolve(agent.Command, arguments);
        var start = new ProcessStartInfo(file, line)
        {
            WorkingDirectory = data.Root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment.Clear();
        foreach (var (name, value) in data.BuildEnvironment(agent, profile)) start.Environment[name] = value;
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(CommandTimeout);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return (await output, await error);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            throw;
        }
    }
}
