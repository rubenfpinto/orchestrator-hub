using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Orchestrator.Contracts;
using Orchestrator.Hub.Auth;

namespace Orchestrator.Tests;

public sealed class SecurityTests
{
    [Fact]
    public async Task Setup_needs_the_console_code_and_a_confirmed_second_factor()
    {
        await using var hub = await TestHub.Start();

        var wrong = await hub.Http.PostAsJsonAsync("/api/auth/setup", new SetupRequest("WRONG", TestHub.Email, TestHub.Password));
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        (await hub.Http.PostAsJsonAsync("/api/auth/setup", new SetupRequest(hub.SetupCode, TestHub.Email, TestHub.Password))).EnsureSuccessStatusCode();
        // Sem confirmar o 2FA a conta não serve para entrar.
        var early = await hub.Http.PostAsJsonAsync("/api/auth/login", new LoginRequest(TestHub.Email, TestHub.Password, ""));
        Assert.Equal(HttpStatusCode.Unauthorized, early.StatusCode);

        await hub.CreateAccount();
        var again = await hub.Http.PostAsJsonAsync("/api/auth/setup", new SetupRequest(hub.SetupCode, "other@example.com", TestHub.Password));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Login_needs_password_and_code_and_a_recovery_code_works_once()
    {
        await using var hub = await TestHub.Start();
        var setup = await hub.Http.PostAsJsonAsync("/api/auth/setup", new SetupRequest(hub.SetupCode, TestHub.Email, TestHub.Password));
        var key = (await setup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString()!;
        var confirm = await hub.Http.PostAsJsonAsync("/api/auth/setup/confirm", new ConfirmSetupRequest(hub.SetupCode, Totp.Now(key)));
        var recovery = (await confirm.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recoveryCodes")[0].GetString()!;

        async Task<HttpStatusCode> Login(string password, string code) =>
            (await hub.NewClient().PostAsJsonAsync("/api/auth/login", new LoginRequest(TestHub.Email, password, code))).StatusCode;

        Assert.Equal(HttpStatusCode.Unauthorized, await Login(TestHub.Password, "000"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Login("wrong password", Totp.Now(key)));
        Assert.Equal(HttpStatusCode.OK, await Login(TestHub.Password, Totp.Now(key)));
        Assert.Equal(HttpStatusCode.OK, await Login(TestHub.Password, recovery));
        Assert.Equal(HttpStatusCode.Unauthorized, await Login(TestHub.Password, recovery));
    }

    [Fact]
    public async Task Repeated_failures_lock_the_account()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var client = hub.NewClient();
        for (var i = 0; i < 5; i++) await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(TestHub.Email, "wrong", "000000"));
        var correct = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(TestHub.Email, TestHub.Password, Totp.Now(hub.TotpKey)));
        Assert.Equal(HttpStatusCode.TooManyRequests, correct.StatusCode);
    }

    [Fact]
    public async Task Authentication_routes_are_rate_limited()
    {
        await using var hub = await TestHub.Start(authAttempts: 2);
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++) codes.Add((await hub.Http.PostAsJsonAsync("/api/auth/setup", new SetupRequest("X", "a@example.com", "x"))).StatusCode);
        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests], codes);
    }

    [Theory]
    [InlineData("/api/teams")]
    [InlineData("/api/push/key")]
    public async Task Data_needs_a_session(string path)
    {
        await using var hub = await TestHub.Start();
        Assert.Equal(HttpStatusCode.Unauthorized, (await hub.NewClient().GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Other_sites_cannot_send_commands_or_open_the_realtime_connection()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();

        foreach (var origin in new[] { "https://evil.example", null })
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/teams/pairing-codes");
            hub.Http.DefaultRequestHeaders.Remove("Origin");
            if (origin is not null) request.Headers.Add("Origin", origin);
            Assert.Equal(HttpStatusCode.Forbidden, (await hub.Http.SendAsync(request)).StatusCode);
        }

        await using var connection = hub.BrowserConnection("https://evil.example");
        await Assert.ThrowsAnyAsync<Exception>(() => connection.StartAsync());
    }

    [Fact]
    public async Task Pairing_code_works_once_and_a_removed_team_loses_access()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var created = await hub.Http.PostAsync("/api/teams/pairing-codes", null);
        var code = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

        var first = await hub.NewClient().PostAsJsonAsync(HubRoutes.Pair, new PairRequest(code, "PC-1"));
        var second = await hub.NewClient().PostAsJsonAsync(HubRoutes.Pair, new PairRequest(code, "PC-2"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);

        var team = (await first.Content.ReadFromJsonAsync<PairResponse>())!;
        HubConnection Runner(string token) => new HubConnectionBuilder()
            .WithUrl(hub.Url + HubRoutes.Runner, o => o.Headers["Authorization"] = $"Bearer {team.TeamId}.{token}").Build();

        await using var forged = Runner(new string('A', 64));
        await Assert.ThrowsAnyAsync<Exception>(() => forged.StartAsync());

        await using var runner = Runner(team.Token);
        await runner.StartAsync();
        var closed = new TaskCompletionSource();
        runner.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        (await hub.Http.DeleteAsync($"/api/teams/{team.TeamId}")).EnsureSuccessStatusCode();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await using var retry = Runner(team.Token);
        await Assert.ThrowsAnyAsync<Exception>(() => retry.StartAsync());
    }
}
