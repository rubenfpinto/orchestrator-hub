using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Orchestrator.Hub.Data;

namespace Orchestrator.Hub.Auth;

public sealed record SetupRequest(string SetupCode, string Email, string Password);
public sealed record ConfirmSetupRequest(string SetupCode, string Code);
public sealed record LoginRequest(string Email, string Password, string Code);
public sealed record AuthState(bool SetupRequired, bool Authenticated, string? Email);

/// <summary>
/// Código de uso único mostrado na consola do servidor enquanto não houver conta.
/// Impede que outra pessoa crie a conta antes do dono num Hub acabado de instalar.
/// </summary>
public sealed class SetupCode
{
    public string Value { get; } = Secrets.NewCode(12);

    public bool Matches(string? code) => Secrets.Matches(Secrets.NormalizeCode(code), Secrets.Hash(Value));
}

public static class AuthEndpoints
{
    public const string RateLimit = "auth";
    private const string Issuer = "Orchestrator";
    private const int RecoveryCodes = 8;

    /// <summary>A conta só conta como criada depois de o 2FA estar confirmado.</summary>
    public static Task<bool> IsSetupRequired(HubDb db) => db.Users.AllAsync(u => !u.TwoFactorEnabled);

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth");

        group.MapGet("/state", async (HttpContext http, HubDb db) =>
            new AuthState(await IsSetupRequired(db), http.User.Identity?.IsAuthenticated == true, http.User.Identity?.Name));

        group.MapPost("/setup", async (SetupRequest body, SetupCode setup, HubDb db, UserManager<IdentityUser> users) =>
        {
            if (!await IsSetupRequired(db)) return Error(409, "setup_done");
            if (!setup.Matches(body.SetupCode)) return Error(401, "invalid_setup_code");

            // Uma configuração a meio (sem 2FA confirmado) recomeça do princípio.
            foreach (var pending in await users.Users.ToListAsync()) await users.DeleteAsync(pending);

            var user = new IdentityUser { UserName = body.Email, Email = body.Email };
            var result = await users.CreateAsync(user, body.Password);
            if (!result.Succeeded) return Error(400, "invalid_account", string.Join(" ", result.Errors.Select(e => e.Description)));

            await users.ResetAuthenticatorKeyAsync(user);
            var key = await users.GetAuthenticatorKeyAsync(user);
            var uri = $"otpauth://totp/{Issuer}:{Uri.EscapeDataString(body.Email)}?secret={key}&issuer={Issuer}&digits=6";
            return Results.Ok(new { key, uri });
        }).RequireRateLimiting(RateLimit);

        group.MapPost("/setup/confirm", async (ConfirmSetupRequest body, SetupCode setup, HubDb db, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, Audit audit) =>
        {
            if (!await IsSetupRequired(db)) return Error(409, "setup_done");
            if (!setup.Matches(body.SetupCode)) return Error(401, "invalid_setup_code");
            var user = await users.Users.FirstOrDefaultAsync();
            if (user is null) return Error(400, "setup_not_started");
            if (!await VerifyTotp(users, user, body.Code)) return Error(401, "invalid_code");

            await users.SetTwoFactorEnabledAsync(user, true);
            var recovery = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodes);
            await signIn.SignInAsync(user, isPersistent: true);
            await audit.Write("setup");
            return Results.Ok(new { recoveryCodes = recovery });
        }).RequireRateLimiting(RateLimit);

        group.MapPost("/login", async (LoginRequest body, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, Audit audit) =>
        {
            var user = await users.FindByEmailAsync(body.Email ?? "");
            // A mesma resposta em todos os casos, para não revelar o que falhou.
            if (user is null || !user.TwoFactorEnabled) return Error(401, "invalid_login");
            if (await users.IsLockedOutAsync(user)) return Error(429, "locked_out");

            var ok = await users.CheckPasswordAsync(user, body.Password ?? "")
                && (await VerifyTotp(users, user, body.Code)
                    || (await users.RedeemTwoFactorRecoveryCodeAsync(user, (body.Code ?? "").Trim())).Succeeded);
            if (!ok)
            {
                await users.AccessFailedAsync(user);
                await audit.Write("login_failed");
                return Error(401, "invalid_login");
            }
            await users.ResetAccessFailedCountAsync(user);
            await signIn.SignInAsync(user, isPersistent: true);
            await audit.Write("login");
            return Results.Ok();
        }).RequireRateLimiting(RateLimit);

        group.MapPost("/logout", async (SignInManager<IdentityUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.Ok();
        }).RequireAuthorization();
    }

    private static Task<bool> VerifyTotp(UserManager<IdentityUser> users, IdentityUser user, string? code) =>
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, (code ?? "").Replace(" ", ""));

    public static IResult Error(int status, string code, string? detail = null) =>
        Results.Json(new { error = code, detail }, statusCode: status);
}
