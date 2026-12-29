using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Orchestrator.Hub.Data;

namespace Orchestrator.Hub.Auth;

/// <summary>Autentica um runner pelo cabeçalho "Authorization: Bearer {teamId}.{segredo}".</summary>
public sealed class RunnerAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, HubDb db)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme_ = "Runner";
    public const string TeamClaim = "team";
    private const string Prefix = "Bearer ";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();

        var parts = header[Prefix.Length..].Split('.', 2);
        if (parts.Length != 2 || !Guid.TryParse(parts[0], out var teamId)) return AuthenticateResult.Fail("Invalid token");

        var team = await db.Teams.AsNoTracking().FirstOrDefaultAsync(t => t.Id == teamId);
        if (team is null || !Secrets.Matches(parts[1], team.TokenHash)) return AuthenticateResult.Fail("Invalid token");

        var identity = new ClaimsIdentity([new Claim(TeamClaim, teamId.ToString())], Scheme_);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme_));
    }
}
