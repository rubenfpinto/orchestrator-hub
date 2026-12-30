using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Orchestrator.Contracts;
using Orchestrator.Hub;
using Orchestrator.Hub.Auth;
using Orchestrator.Hub.Teams;
using Orchestrator.Runner.Hosting;

namespace Orchestrator.Tests;

/// <summary>Um Hub verdadeiro (Kestrel, SQLite) numa pasta temporária e numa porta livre.</summary>
public sealed class TestHub : IAsyncDisposable
{
    public const string Email = "owner@example.com";
    public const string Password = "correct horse battery";

    private readonly WebApplication _app;
    private readonly CookieContainer _cookies = new();

    public string Url { get; }
    public string Folder { get; }
    public HttpClient Http { get; }
    public string TotpKey { get; private set; } = "";
    public IServiceProvider Services => _app.Services;
    public string SetupCode => Services.GetRequiredService<SetupCode>().Value;

    private TestHub(WebApplication app, string folder)
    {
        (_app, Folder, Url) = (app, folder, app.Urls.First());
        Http = NewClient(_cookies);
    }

    public HttpClient NewClient(CookieContainer? cookies = null)
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies ?? new CookieContainer() }) { BaseAddress = new Uri(Url) };
        client.DefaultRequestHeaders.Add("Origin", Url);
        return client;
    }

    public static async Task<TestHub> Start(int authAttempts = 1000, int agentsPerAccount = 50)
    {
        var folder = Directory.CreateTempSubdirectory("orchestrator-tests-").FullName;
        var app = await HubApp.Build(["--Urls=http://127.0.0.1:0", $"--Hub:DataDir={Path.Combine(folder, "hub")}", $"--Hub:AuthAttemptsPerMinute={authAttempts}", $"--Hub:AgentsPerAccount={agentsPerAccount}", "--Logging:LogLevel:Default=Warning"]);
        await app.StartAsync();
        return new TestHub(app, folder);
    }

    public async Task CreateAccount()
    {
        var setup = await Http.PostAsJsonAsync("/api/auth/setup", new SetupRequest(SetupCode, Email, Password));
        setup.EnsureSuccessStatusCode();
        TotpKey = (await setup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        (await Http.PostAsJsonAsync("/api/auth/setup/confirm", new ConfirmSetupRequest(SetupCode, Totp.Now(TotpKey)))).EnsureSuccessStatusCode();
    }

    public async Task<PairResponse> PairTeam(string name = "PC-1")
    {
        var created = await Http.PostAsync("/api/teams/pairing-codes", null);
        var code = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
        var response = await NewClient().PostAsJsonAsync(HubRoutes.Pair, new PairRequest(code, name));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PairResponse>())!;
    }

    public async Task<TeamView> WaitForTeam(Func<TeamView, bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var teams = await Http.GetFromJsonAsync<List<TeamView>>("/api/teams", timeout.Token);
            if (teams!.FirstOrDefault(condition) is { } team) return team;
            await Task.Delay(50, timeout.Token);
        }
    }

    public HubConnection BrowserConnection(string? origin = null) => new HubConnectionBuilder()
        .WithUrl(Url + HubRoutes.App, o =>
        {
            o.Cookies = _cookies;
            o.Headers["Origin"] = origin ?? Url;
        }).Build();

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        await StopHosts();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(Folder, true);
                return;
            }
            catch (Exception e) when (attempt < 50 && e is IOException or UnauthorizedAccessException)
            {
                // O Windows demora um pouco a largar os ficheiros de um processo que acabou.
                await Task.Delay(100);
            }
        }
    }

    /// <summary>Os agentes sobrevivem ao runner: um teste que falhe a meio não os pode deixar a correr.</summary>
    private async Task StopHosts()
    {
        var sessions = Path.Combine(Folder, "state", "sessions");
        if (!Directory.Exists(sessions)) return;
        foreach (var directory in Directory.EnumerateDirectories(sessions))
        {
            using var host = new HostConnection(directory, (_, _) => { });
            await host.Kill();
        }
    }
}
