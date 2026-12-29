using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Orchestrator.Contracts;
using Orchestrator.Hub.Auth;
using Orchestrator.Hub.Data;
using Orchestrator.Hub.Push;
using Orchestrator.Hub.Teams;

namespace Orchestrator.Hub;

public static class HubApp
{
    private const int MinPasswordLength = 12;
    private const int MaxFailedLogins = 5;
    private const int LockoutMinutes = 15;
    /// <summary>Tem de caber o conteúdo inteiro de um terminal ou de um documento do projecto.</summary>
    private const long MaxRunnerMessage = 8 * 1024 * 1024;
    private const long MaxAppMessage = 512 * 1024;

    public static async Task<WebApplication> Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
        var options = builder.Configuration.GetSection(HubOptions.Section).Get<HubOptions>() ?? new HubOptions();
        var dataDir = Path.GetFullPath(options.DataDir, builder.Environment.ContentRootPath);
        Directory.CreateDirectory(dataDir);

        var services = builder.Services;
        services.Configure<HubOptions>(builder.Configuration.GetSection(HubOptions.Section));
        services.AddDbContext<HubDb>(o => o.UseSqlite($"Data Source={Path.Combine(dataDir, "hub.db")}"));
        services.AddDataProtection().SetApplicationName("Orchestrator").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));

        AddAuthentication(services, options);

        services.AddSignalR()
            .AddHubOptions<RunnerHub>(o => o.MaximumReceiveMessageSize = MaxRunnerMessage)
            .AddHubOptions<AppHub>(o => o.MaximumReceiveMessageSize = MaxAppMessage);
        services.AddHttpContextAccessor();
        services.AddHttpClient();
        services.AddScoped<Audit>();
        services.AddSingleton<SetupCode>();
        services.AddSingleton<TeamRegistry>();
        services.AddSingleton<TerminalViewers>();
        services.AddSingleton<RunnerConnections>();
        services.AddSingleton(VapidKeys.LoadOrCreate(Path.Combine(dataDir, "vapid.json")));
        services.AddSingleton<PushQueue>();
        services.AddHostedService<PushSender>();

        // O proxy (Tailscale Serve, Caddy…) corre na mesma máquina; só se confia no loopback, que é o valor por omissão.
        services.Configure<ForwardedHeadersOptions>(o => o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);

        var app = builder.Build();
        app.UseForwardedHeaders();
        app.Use(SecurityHeaders);
        app.Use(CheckOrigin);
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        AuthEndpoints.Map(app);
        TeamEndpoints.Map(app);
        PushEndpoints.Map(app);
        app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
        app.MapHub<RunnerHub>(HubRoutes.Runner);
        app.MapHub<AppHub>(HubRoutes.App);
        app.Map("/api/{**rest}", () => Results.NotFound());
        app.MapFallbackToFile("index.html");

        await Prepare(app);
        return app;
    }

    private static void AddAuthentication(IServiceCollection services, HubOptions options)
    {
        services.AddIdentityCore<IdentityUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                // O comprimento protege mais do que exigir símbolos; o 2FA é sempre obrigatório.
                o.Password.RequiredLength = MinPasswordLength;
                o.Password.RequireDigit = o.Password.RequireLowercase = o.Password.RequireUppercase = o.Password.RequireNonAlphanumeric = false;
                o.Lockout.MaxFailedAccessAttempts = MaxFailedLogins;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(LockoutMinutes);
            })
            .AddEntityFrameworkStores<HubDb>()
            .AddSignInManager()
            .AddDefaultTokenProviders();

        var auth = services.AddAuthentication(IdentityConstants.ApplicationScheme);
        auth.AddIdentityCookies();
        auth.AddScheme<AuthenticationSchemeOptions, RunnerAuthentication>(RunnerAuthentication.Scheme_, null);
        services.AddAuthorization();
        services.ConfigureApplicationCookie(o =>
        {
            o.Cookie.Name = "orchestrator";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.ExpireTimeSpan = TimeSpan.FromDays(options.LoginDays);
            o.SlidingExpiration = true;
            // É uma API: responde com o código em vez de redireccionar para uma página de login.
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
        });

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(AuthEndpoints.RateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = options.AuthAttemptsPerMinute, Window = TimeSpan.FromMinutes(1) }));
        });
    }

    private static Task SecurityHeaders(HttpContext http, RequestDelegate next)
    {
        var h = http.Response.Headers;
        h.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; font-src 'self' data:; style-src 'self' 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
        h.XContentTypeOptions = "nosniff";
        h.XFrameOptions = "DENY";
        h["Referrer-Policy"] = "no-referrer";
        return next(http);
    }

    /// <summary>
    /// Pedidos que alteram coisas e a ligação em tempo real só da própria página: outro site aberto no browser
    /// não pode mandar comandos com a sessão do utilizador. Os runners não usam cookies e não enviam Origin.
    /// </summary>
    private static Task CheckOrigin(HttpContext http, RequestDelegate next)
    {
        var request = http.Request;
        var realtime = request.Path.StartsWithSegments(HubRoutes.App);
        var fromRunner = request.Path.StartsWithSegments(HubRoutes.Runner) || request.Path.Equals(HubRoutes.Pair);
        if (!fromRunner && (realtime || !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))))
        {
            var origin = request.Headers.Origin.ToString();
            var same = Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                && string.Equals(uri.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase);
            // Um GET sem Origin vem da própria página ou de fora de um browser (os browsers enviam-no sempre no WebSocket).
            var allowed = same || (origin.Length == 0 && realtime && HttpMethods.IsGet(request.Method) && !http.WebSockets.IsWebSocketRequest);
            if (!allowed)
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }
        }
        return next(http);
    }

    private static async Task Prepare(WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDb>();
        await db.Database.MigrateAsync();
        if (await AuthEndpoints.IsSetupRequired(db))
        {
            // Vai para a consola e não para o log: é um segredo, embora deixe de servir assim que a conta existir.
            Console.WriteLine($"{Environment.NewLine}  No account yet. Setup code: {app.Services.GetRequiredService<SetupCode>().Value}{Environment.NewLine}");
        }
    }
}
