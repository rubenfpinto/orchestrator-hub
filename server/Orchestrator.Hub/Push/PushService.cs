using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Orchestrator.Hub.Data;

namespace Orchestrator.Hub.Push;

/// <summary>Par de chaves VAPID deste Hub. Se mudar, todos os dispositivos têm de voltar a subscrever.</summary>
public sealed record VapidKeys(string PublicKey, string PrivateKey)
{
    public static VapidKeys LoadOrCreate(string file)
    {
        if (File.Exists(file)) return JsonSerializer.Deserialize<VapidKeys>(File.ReadAllText(file))!;
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ec.ExportParameters(true);
        byte[] uncompressedPoint = [4, .. p.Q.X!, .. p.Q.Y!];
        var keys = new VapidKeys(Base64Url(uncompressedPoint), Base64Url(p.D!));
        File.WriteAllText(file, JsonSerializer.Serialize(keys));
        return keys;
    }

    private static string Base64Url(byte[] bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);
}

public sealed class PushQueue
{
    private const int Capacity = 200;
    private readonly Channel<Notification> _channel = Channel.CreateBounded<Notification>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest });

    public void Enqueue(Notification notification) => _channel.Writer.TryWrite(notification);

    public IAsyncEnumerable<Notification> ReadAll(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>Envia as notificações em segundo plano, para um serviço de push lento não atrasar os runners.</summary>
public sealed class PushSender(PushQueue queue, IServiceScopeFactory scopes, VapidKeys keys, IOptions<HubOptions> options, IHttpClientFactory http, ILogger<PushSender> log) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int TimeToLiveSeconds = 24 * 60 * 60;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var notification in queue.ReadAll(stoppingToken))
        {
            try
            {
                await Deliver(notification, stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Push notification failed");
            }
        }
    }

    private async Task Deliver(Notification n, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDb>();
        using var vapid = new VapidAuthentication(keys.PublicKey, keys.PrivateKey) { Subject = options.Value.PushSubject };
        var client = new PushServiceClient(http.CreateClient(nameof(PushSender)));

        foreach (var device in await db.PushDevices.AsNoTracking().ToListAsync(ct))
        {
            var payload = JsonSerializer.Serialize(new
            {
                title = $"{n.TeamName} · {n.Session.Title}",
                body = Notifications.Text(n, device.Language),
                url = $"/teams/{n.TeamId}/sessions/{n.Session.Id}",
                tag = n.Session.Id,
            }, Json);
            var subscription = new PushSubscription { Endpoint = device.Endpoint };
            subscription.SetKey(PushEncryptionKeyName.P256DH, device.P256dh);
            subscription.SetKey(PushEncryptionKeyName.Auth, device.Auth);
            var message = new PushMessage(payload) { Urgency = PushMessageUrgency.High, TimeToLive = TimeToLiveSeconds };
            try
            {
                await client.RequestPushMessageDeliveryAsync(subscription, message, vapid, ct);
            }
            catch (PushServiceClientException e) when (e.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
            {
                // O dispositivo desinstalou a app ou retirou a permissão.
                await db.PushDevices.Where(d => d.Id == device.Id).ExecuteDeleteAsync(ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Push to device {Device} failed", device.Id);
            }
        }
    }
}
