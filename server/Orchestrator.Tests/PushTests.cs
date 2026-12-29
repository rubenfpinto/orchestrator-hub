using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Orchestrator.Contracts;
using Orchestrator.Hub.Data;

namespace Orchestrator.Tests;

public sealed class PushTests
{
    private static string Base64Url(byte[] bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);

    /// <summary>Um serviço de push a fingir, que devolve o código pedido e guarda o que recebe.</summary>
    private static async Task<(WebApplication App, Task<(string Authorization, string Encoding, long Length)> Received)> FakePushService(int status)
    {
        var received = new TaskCompletionSource<(string, string, long)>();
        var builder = WebApplication.CreateSlimBuilder();
        var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapPost("/device", async (HttpRequest request) =>
        {
            using var body = new MemoryStream();
            await request.Body.CopyToAsync(body);
            received.TrySetResult((request.Headers.Authorization.ToString(), request.Headers.ContentEncoding.ToString(), body.Length));
            return Results.StatusCode(status);
        });
        await app.StartAsync();
        return (app, received.Task);
    }

    [Theory]
    [InlineData(201, 1)]
    [InlineData(410, 0)]
    public async Task Agent_that_needs_the_user_sends_an_encrypted_push(int status, int devicesLeft)
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var team = await hub.PairTeam();
        var (service, received) = await FakePushService(status);
        await using var _ = service;

        using var phone = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var q = phone.ExportParameters(false).Q;
        await using var scope = hub.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDb>();
        db.PushDevices.Add(new PushDevice
        {
            UserId = "1", Language = "pt", Endpoint = service.Urls.First() + "/device",
            P256dh = Base64Url([4, .. q.X!, .. q.Y!]), Auth = Base64Url(RandomNumberGenerator.GetBytes(16)),
        });
        await db.SaveChangesAsync();

        await using var runner = new HubConnectionBuilder()
            .WithUrl(hub.Url + HubRoutes.Runner, o => o.Headers["Authorization"] = $"Bearer {team.TeamId}.{team.Token}").Build();
        await runner.StartAsync();
        var session = new SessionInfo { Id = "1", ProjectId = "p", ProjectName = "P", Title = "T", Kind = SessionKind.Free, Agent = "a", Profile = "d", Activity = AgentActivity.Working };
        await runner.InvokeAsync(nameof(IRunnerHub.PublishSnapshot), new RunnerSnapshot("PC", "1", [], [], [session]));
        await runner.InvokeAsync(nameof(IRunnerHub.SessionChanged), session with { Activity = AgentActivity.NeedsAttention });

        var (authorization, encoding, length) = await received.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("vapid", authorization, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("aes128gcm", encoding);
        Assert.True(length > 0);

        // 410 = o dispositivo já não existe: deixa de se tentar.
        var left = -1;
        for (var i = 0; i < 40 && left != devicesLeft; i++, await Task.Delay(50)) left = await db.PushDevices.CountAsync();
        Assert.Equal(devicesLeft, left);
    }
}
