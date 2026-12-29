using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Orchestrator.Contracts;
using Orchestrator.Hub.Auth;
using Orchestrator.Hub.Data;

namespace Orchestrator.Hub.Teams;

public sealed record RenameRequest(string Name);

public static class TeamEndpoints
{
    private const int CodeLength = 10;
    private const int MaxName = 60;

    public static void Map(IEndpointRouteBuilder app)
    {
        // Chamado pelo runner, sem sessão: a prova é o código de uso único criado na interface.
        app.MapPost(HubRoutes.Pair, async (PairRequest body, HubDb db, Audit audit) =>
        {
            var hash = Secrets.Hash(Secrets.NormalizeCode(body.Code));
            var now = DateTime.UtcNow;
            // Apagar é o que gasta o código: dois pedidos ao mesmo tempo não o usam os dois.
            var used = await db.PairingCodes.Where(c => c.CodeHash == hash && c.ExpiresAt > now).ExecuteDeleteAsync();
            if (used == 0) return AuthEndpoints.Error(401, "invalid_pairing_code");

            var name = string.IsNullOrWhiteSpace(body.MachineName) ? "PC" : body.MachineName.Trim();
            if (name.Length > MaxName) name = name[..MaxName];
            var token = Secrets.NewToken();
            var team = new Team { Name = name, MachineName = name, TokenHash = Secrets.Hash(token) };
            db.Teams.Add(team);
            await db.SaveChangesAsync();
            await audit.Write("team_paired", team.Id, name);
            return Results.Ok(new PairResponse(team.Id.ToString(), token));
        }).RequireRateLimiting(AuthEndpoints.RateLimit);

        var teams = app.MapGroup("/api/teams").RequireAuthorization();

        teams.MapGet("/", async (HubDb db, TeamRegistry registry) =>
            (await db.Teams.AsNoTracking().OrderBy(t => t.Name).ToListAsync()).Select(registry.View));

        teams.MapPost("/pairing-codes", async (HubDb db, IOptions<HubOptions> options) =>
        {
            var now = DateTime.UtcNow;
            await db.PairingCodes.Where(c => c.ExpiresAt <= now).ExecuteDeleteAsync();
            var code = Secrets.NewCode(CodeLength);
            var expires = now.AddMinutes(options.Value.PairingCodeMinutes);
            db.PairingCodes.Add(new PairingCode { CodeHash = Secrets.Hash(code), ExpiresAt = expires });
            await db.SaveChangesAsync();
            return Results.Ok(new { code = $"{code[..5]}-{code[5..]}", expiresAt = expires });
        });

        teams.MapPut("/{teamId:guid}", async (Guid teamId, RenameRequest body, HubDb db, TeamRegistry registry, IHubContext<AppHub, IAppClient> clients) =>
        {
            var name = (body.Name ?? "").Trim();
            if (name.Length is 0 or > MaxName) return AuthEndpoints.Error(400, ErrorCodes.InvalidRequest);
            var team = await db.Teams.FindAsync(teamId);
            if (team is null) return Results.NotFound();
            team.Name = name;
            await db.SaveChangesAsync();
            await clients.Clients.All.TeamChanged(registry.View(team));
            return Results.Ok();
        });

        teams.MapDelete("/{teamId:guid}", async (Guid teamId, HubDb db, TeamRegistry registry, RunnerConnections connections, IHubContext<AppHub, IAppClient> clients, Audit audit) =>
        {
            await db.Teams.Where(t => t.Id == teamId).ExecuteDeleteAsync();
            // Sem isto, a ligação já aberta continuava a funcionar com um token apagado.
            if (registry.ConnectionOf(teamId) is { } connection) connections.Abort(connection);
            registry.Remove(teamId);
            await clients.Clients.All.TeamRemoved(teamId);
            await audit.Write("team_removed", teamId);
            return Results.Ok();
        });

        teams.MapGet("/{teamId:guid}/projects/{projectId}", async (Guid teamId, string projectId, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetProject(projectId, ct))));

        teams.MapGet("/{teamId:guid}/projects/{projectId}/tasks/{file}", async (Guid teamId, string projectId, string file, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetTask(projectId, file, ct))));

        teams.MapPost("/{teamId:guid}/sessions", async (Guid teamId, StartSessionRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.StartSession(body, ct));
            await audit.Write("session_start", teamId, result.Value?.Title ?? $"{body.ProjectId}: {result.ErrorCode}");
            return ToResult(result);
        });

        teams.MapPost("/{teamId:guid}/sessions/{sessionId}/resume", async (Guid teamId, string sessionId, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.ResumeSession(sessionId, ct));
            await audit.Write("session_resume", teamId, result.Value?.Title ?? $"{sessionId}: {result.ErrorCode}");
            return ToResult(result);
        });

        teams.MapPost("/{teamId:guid}/sessions/{sessionId}/stop", async (Guid teamId, string sessionId, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.StopSession(sessionId, ct));
            await audit.Write("session_stop", teamId, result.Value?.Title ?? $"{sessionId}: {result.ErrorCode}");
            return ToResult(result);
        });
    }

    private static IResult ToResult<T>(CommandResult<T> result) => result.ErrorCode switch
    {
        null => Results.Ok(result.Value),
        ErrorCodes.ProjectNotFound or ErrorCodes.TaskNotFound or ErrorCodes.SessionNotFound => AuthEndpoints.Error(404, result.ErrorCode, result.Detail),
        ErrorCodes.SessionRunning => AuthEndpoints.Error(409, result.ErrorCode, result.Detail),
        ErrorCodes.TeamOffline or ErrorCodes.TeamTimeout => AuthEndpoints.Error(503, result.ErrorCode, result.Detail),
        _ => AuthEndpoints.Error(400, result.ErrorCode, result.Detail),
    };
}
