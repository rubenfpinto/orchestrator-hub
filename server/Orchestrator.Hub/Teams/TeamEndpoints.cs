using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Orchestrator.Contracts;
using Orchestrator.Hub.Auth;
using Orchestrator.Hub.Data;

namespace Orchestrator.Hub.Teams;

public sealed record RenameRequest(string Name);

public sealed record RemoveCopyRequest(bool Force = false);

public sealed record ProfileLabelRequest(string Label);

public sealed record DefaultProfileRequest(string Profile);

public sealed record AddProjectRequest(string Folder);

public sealed record ArchiveProjectRequest(bool Archived);

public sealed record LimitRequest(int Max);

public sealed record PlanRequest(string Plan);

public sealed record MoveTaskRequest(BoardColumn? Column);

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

        // Só leitura. O conteúdo passa por aqui mas não fica guardado no Hub.
        teams.MapGet("/{teamId:guid}/projects/{projectId}/changes", async (Guid teamId, string projectId, string? copy, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetChanges(projectId, copy, ct))));

        teams.MapGet("/{teamId:guid}/projects/{projectId}/changes/file", async (Guid teamId, string projectId, string? copy, string path, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetFileChanges(projectId, copy, path, ct))));

        teams.MapGet("/{teamId:guid}/projects/{projectId}/folder", async (Guid teamId, string projectId, string? copy, string? path, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetFolder(projectId, copy, path ?? "", ct))));

        teams.MapGet("/{teamId:guid}/projects/{projectId}/file", async (Guid teamId, string projectId, string? copy, string path, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetFile(projectId, copy, path, ct))));

        teams.MapGet("/{teamId:guid}/project-folders", async (Guid teamId, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetProjectFolders(ct))));

        teams.MapPost("/{teamId:guid}/projects", async (Guid teamId, AddProjectRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.AddProject(body.Folder ?? "", ct));
            await audit.Write("project_add", teamId, result.Value?.Id ?? result.ErrorCode);
            return ToResult(result);
        });

        teams.MapPut("/{teamId:guid}/projects/{projectId}/archived", async (Guid teamId, string projectId, ArchiveProjectRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.ArchiveProject(projectId, body.Archived, ct));
            await audit.Write(body.Archived ? "project_archive" : "project_restore", teamId, result.Value?.Id ?? $"{projectId}: {result.ErrorCode}");
            return ToResult(result);
        });

        teams.MapGet("/{teamId:guid}/projects/{projectId}/models", async (Guid teamId, string projectId, string agent, string profile, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetModels(projectId, agent, profile, ct))));

        teams.MapPost("/{teamId:guid}/sessions", async (Guid teamId, StartSessionRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.StartSession(body, ct));
            await audit.Write("session_start", teamId, result.Value?.Title ?? $"{body.ProjectId}: {result.ErrorCode}");
            return ToResult(result);
        });

        teams.MapPost("/{teamId:guid}/sessions/preview", async (Guid teamId, StartSessionRequest body, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.PreviewSession(body, ct))));

        teams.MapPost("/{teamId:guid}/projects/{projectId}/manager", async (Guid teamId, string projectId, bool? fresh, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.OpenManager(projectId, fresh == true, ct));
            await audit.Write("manager_open", teamId, result.Value?.Title ?? $"{projectId}: {result.ErrorCode}");
            return ToResult(result);
        });

        // O plano passa por aqui mas não fica guardado no Hub: regista-se só quem o aprovou.
        teams.MapGet("/{teamId:guid}/projects/{projectId}/plan", async (Guid teamId, string projectId, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetPlan(projectId, ct))));

        teams.MapPost("/{teamId:guid}/projects/{projectId}/plan/approve", async (Guid teamId, string projectId, PlanRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.ApprovePlan(projectId, body.Plan ?? "", ct));
            await audit.Write("plan_approve", teamId, $"{projectId}: {result.ErrorCode ?? $"{result.Value!.Id}, {result.Value.Steps.Count} steps"}");
            return ToResult(result);
        });

        teams.MapPost("/{teamId:guid}/projects/{projectId}/plan/stop", async (Guid teamId, string projectId, PlanRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.StopPlan(projectId, body.Plan ?? "", ct));
            await audit.Write("plan_stop", teamId, $"{projectId}: {result.ErrorCode ?? result.Value!.Id}");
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

        teams.MapPost("/{teamId:guid}/sessions/{sessionId}/front", async (Guid teamId, string sessionId, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.MoveSessionToFront(sessionId, ct));
            await audit.Write("queue_front", teamId, result.Value?.Title ?? $"{sessionId}: {result.ErrorCode}");
            return ToResult(result);
        });

        // Só muda de coluna. Para lançar um agente usa-se a rota das sessões, que também actualiza o quadro.
        teams.MapPut("/{teamId:guid}/projects/{projectId}/board/{file}", async (Guid teamId, string projectId, string file, MoveTaskRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.MoveTask(projectId, file, body.Column, ct));
            await audit.Write(body.Column == BoardColumn.Done ? "task_complete" : "task_move", teamId, $"{projectId}/{file}: {result.ErrorCode ?? body.Column?.ToString() ?? "-"}");
            return ToResult(result);
        });

        // ?project= escolhe o projecto; sem ele, é o limite do PC.
        teams.MapPut("/{teamId:guid}/limit", async (Guid teamId, string? project, LimitRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.SetAgentLimit(project, body.Max, ct));
            await audit.Write("limit_change", teamId, $"{project ?? "PC"}: {(result.ErrorCode ?? body.Max.ToString())}");
            return ToResult(result);
        });

        var accounts = app.MapGroup("/api/account-limits").RequireAuthorization();

        accounts.MapGet("/", async (HubDb db, IOptions<HubOptions> options) => new
        {
            Default = options.Value.AgentsPerAccount,
            Accounts = await db.AccountLimits.AsNoTracking().ToDictionaryAsync(l => l.Account, l => l.Max),
        });

        accounts.MapPut("/{account:regex(^[0-9A-F]{{16}}$)}", async (string account, LimitRequest body, HubDb db, Audit audit) =>
        {
            if (body.Max is < 1 or > Limits.Highest) return AuthEndpoints.Error(400, ErrorCodes.InvalidRequest);
            if (await db.AccountLimits.FindAsync(account) is { } limit) limit.Max = body.Max;
            else db.AccountLimits.Add(new AccountLimit { Account = account, Max = body.Max });
            await db.SaveChangesAsync();
            await audit.Write("limit_change", null, $"{account}: {body.Max}");
            return Results.Ok();
        });

        // A conversa e os pedidos passam por aqui mas não ficam guardados no Hub.
        teams.MapGet("/{teamId:guid}/sessions/{sessionId}/chat", async (Guid teamId, string sessionId, long? before, long? after, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetChat(sessionId, before, after, ct))));

        teams.MapGet("/{teamId:guid}/sessions/{sessionId}/requests/{requestId}", async (Guid teamId, string sessionId, string requestId, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetAgentRequest(sessionId, requestId, ct))));

        teams.MapPost("/{teamId:guid}/sessions/{sessionId}/requests/{requestId}", async (Guid teamId, string sessionId, string requestId, RequestAnswer body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.AnswerAgentRequest(sessionId, requestId, body, ct));
            // Só a ferramenta e a escolha: o conteúdo pode ter dados do projecto.
            await audit.Write("request_answer", teamId, $"{sessionId}: {body.Choice} {result.Value ?? result.ErrorCode}");
            return ToResult(result);
        });

        teams.MapGet("/{teamId:guid}/sessions/{sessionId}/copy", async (Guid teamId, string sessionId, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetCopy(sessionId, ct))));

        teams.MapPost("/{teamId:guid}/sessions/{sessionId}/copy/merge", async (Guid teamId, string sessionId, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.MergeCopy(sessionId, ct));
            await audit.Write("copy_merge", teamId, CopyAudit(sessionId, result));
            return ToResult(result);
        });

        teams.MapPost("/{teamId:guid}/sessions/{sessionId}/copy/remove", async (Guid teamId, string sessionId, RemoveCopyRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.RemoveCopy(sessionId, body.Force, ct));
            await audit.Write(body.Force ? "copy_remove_forced" : "copy_remove", teamId, CopyAudit(sessionId, result));
            return ToResult(result);
        });

        teams.MapGet("/{teamId:guid}/roles/{role}", async (Guid teamId, string role, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetRole(role, ct))));

        // Um papel mudado fica a valer para os agentes seguintes: regista-se quem mudou, mas não o conteúdo.
        teams.MapPut("/{teamId:guid}/roles/{role}", async (Guid teamId, string role, RoleChange body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.SaveRole(role, body, ct));
            await audit.Write("role_change", teamId, result.Value?.Role.Id ?? result.ErrorCode);
            return ToResult(result);
        });

        teams.MapPost("/{teamId:guid}/roles/{role}/restore", async (Guid teamId, string role, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.RestoreRole(role, ct));
            await audit.Write("role_restore", teamId, result.Value?.Role.Id ?? result.ErrorCode);
            return ToResult(result);
        });

        // As contas passam por aqui mas não ficam guardadas no Hub.
        teams.MapGet("/{teamId:guid}/accounts", async (Guid teamId, bool? refresh, TeamRegistry registry) =>
            ToResult(await registry.Send(teamId, (r, ct) => r.GetAccounts(refresh == true, ct))));

        teams.MapPost("/{teamId:guid}/agents/{agent}/profiles", async (Guid teamId, string agent, ProfileLabelRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.CreateProfile(agent, body.Label ?? "", ct));
            await audit.Write("profile_create", teamId, $"{agent}: {result.Value?.Id ?? result.ErrorCode}");
            return ToResult(result);
        });

        teams.MapPut("/{teamId:guid}/agents/{agent}/profiles/{profile}", async (Guid teamId, string agent, string profile, ProfileLabelRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.RenameProfile(agent, profile, body.Label ?? "", ct));
            await audit.Write("profile_rename", teamId, $"{agent}: {result.Value?.Id ?? result.ErrorCode}");
            return ToResult(result);
        });

        teams.MapPut("/{teamId:guid}/agents/{agent}/default-profile", async (Guid teamId, string agent, DefaultProfileRequest body, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.SetDefaultProfile(agent, body.Profile ?? "", ct));
            await audit.Write("profile_default", teamId, $"{agent}: {result.Value?.Id ?? result.ErrorCode}");
            return ToResult(result);
        });

        teams.MapPost("/{teamId:guid}/agents/{agent}/profiles/{profile}/login", async (Guid teamId, string agent, string profile, TeamRegistry registry, Audit audit) =>
        {
            var result = await registry.Send(teamId, (r, ct) => r.StartLogin(agent, profile, ct));
            await audit.Write("profile_login", teamId, result.Value?.Title ?? $"{agent}: {result.ErrorCode}");
            return ToResult(result);
        });
    }

    private static string CopyAudit(string sessionId, CommandResult<SessionInfo> result) =>
        result.Value is { Copy: { } copy } session ? $"{session.ProjectName}: {copy.Branch} → {copy.BaseBranch}" : $"{sessionId}: {result.ErrorCode}";

    private static IResult ToResult<T>(CommandResult<T> result) => result.ErrorCode switch
    {
        null => Results.Ok(result.Value),
        ErrorCodes.ProjectNotFound or ErrorCodes.TaskNotFound or ErrorCodes.FileNotFound or ErrorCodes.AgentNotFound or ErrorCodes.RoleNotFound or ErrorCodes.SessionNotFound or ErrorCodes.CopyNotFound => AuthEndpoints.Error(404, result.ErrorCode, result.Detail),
        ErrorCodes.ProjectExists or ErrorCodes.PlanChanged or ErrorCodes.RoleChanged or ErrorCodes.SessionRunning or ErrorCodes.NotQueued or ErrorCodes.TaskNotStarted or ErrorCodes.TaskHasAgent or ErrorCodes.TaskConflict or ErrorCodes.TaskMergeFailed or ErrorCodes.TaskBranchNotCurrent or ErrorCodes.FolderHasChanges or ErrorCodes.RequestClosed or ErrorCodes.CopyBusy or ErrorCodes.CopyHasWork or ErrorCodes.MainOnAnotherBranch or ErrorCodes.MainHasChanges or ErrorCodes.MergeConflict or ErrorCodes.MergeFailed => AuthEndpoints.Error(409, result.ErrorCode, result.Detail),
        ErrorCodes.TeamOffline or ErrorCodes.TeamTimeout => AuthEndpoints.Error(503, result.ErrorCode, result.Detail),
        _ => AuthEndpoints.Error(400, result.ErrorCode, result.Detail),
    };
}
