using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Orchestrator.Contracts;
using Orchestrator.Hub.Auth;
using Orchestrator.Hub.Data;

namespace Orchestrator.Hub.Push;

public sealed record SubscribeRequest(string Endpoint, string P256dh, string Auth, string Language);
public sealed record UnsubscribeRequest(string Endpoint);

public static class PushEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/push").RequireAuthorization();

        group.MapGet("/key", (VapidKeys keys) => Results.Ok(new { publicKey = keys.PublicKey }));

        group.MapPost("/subscribe", async (SubscribeRequest body, ClaimsPrincipal user, HubDb db) =>
        {
            if (!Uri.TryCreate(body.Endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
                || string.IsNullOrEmpty(body.P256dh) || string.IsNullOrEmpty(body.Auth))
                return AuthEndpoints.Error(400, ErrorCodes.InvalidRequest);

            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
            var device = await db.PushDevices.FirstOrDefaultAsync(d => d.Endpoint == body.Endpoint);
            if (device is null)
            {
                db.PushDevices.Add(new PushDevice { UserId = userId, Endpoint = body.Endpoint, P256dh = body.P256dh, Auth = body.Auth, Language = body.Language });
            }
            else
            {
                (device.UserId, device.P256dh, device.Auth, device.Language) = (userId, body.P256dh, body.Auth, body.Language);
            }
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        group.MapPost("/unsubscribe", async (UnsubscribeRequest body, HubDb db) =>
        {
            await db.PushDevices.Where(d => d.Endpoint == body.Endpoint).ExecuteDeleteAsync();
            return Results.Ok();
        });
    }
}
