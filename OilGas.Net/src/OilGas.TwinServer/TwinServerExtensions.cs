using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OilGas.TwinServer.Api;
using OilGas.TwinServer.Hosting;
using OilGas.TwinServer.Hubs;
using OilGas.TwinServer.Security;

namespace OilGas.TwinServer;

/// <summary>Registration of the twin server in an ASP.NET Core application.</summary>
public static class TwinServerExtensions
{
    /// <summary>Cookie scheme used by the Blazor HMI.</summary>
    public const string CookieScheme = "TwinCookie";
    /// <summary>Policy scheme: bearer token when present (always for <c>/api</c>), otherwise the HMI cookie.</summary>
    public const string SmartScheme = "TwinAuto";

    /// <summary>
    /// Add field hosting, user store, audit trail, JWT + cookie authentication, role policies, SignalR and health checks.
    /// Options are bound from the <c>TwinServer</c> configuration section, then <paramref name="configure"/> runs.
    /// </summary>
    public static WebApplicationBuilder AddTwinServer(this WebApplicationBuilder builder, Action<TwinServerOptions>? configure = null)
    {
        var o = new TwinServerOptions();
        builder.Configuration.GetSection(TwinServerOptions.SectionName).Bind(o);
        configure?.Invoke(o);
        var services = builder.Services;
        var dataDir = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, o.DataDirectory));
        Directory.CreateDirectory(dataDir);
        var paths = new TwinServerPaths(dataDir);

        services.AddSingleton(Options.Create(o));
        services.AddSingleton(paths);
        services.AddSingleton(new AuditTrail(o.PersistAudit ? paths.AuditFile : null));
        services.AddSingleton(_ => new UserStore(paths.UsersFile(o.Auth), o.Auth.SeedDemoUsers, o.Auth.MaxFailedLogins, o.Auth.LockoutDuration));
        services.AddSingleton(new JwtTokenService(o.Auth));
        services.AddSingleton<FieldRegistry>();
        services.AddHostedService<TwinHubBroadcaster>();
        services.AddHostedService(sp => sp.GetRequiredService<FieldRegistry>());
        services.AddHealthChecks().AddCheck<FieldsHealthCheck>("fields");

        services.ConfigureHttpJsonOptions(j => ConfigureJson(j.SerializerOptions));
        services.AddSignalR().AddJsonProtocol(j => ConfigureJson(j.PayloadSerializerOptions));

        services.AddAuthentication(SmartScheme)
            .AddPolicyScheme(SmartScheme, "Bearer or cookie", p => p.ForwardDefaultSelector = ctx =>
                ctx.Request.Path.StartsWithSegments("/api") || TwinJwtHandler.GetToken(ctx.Request) is not null ? TwinJwtHandler.SchemeName : CookieScheme)
            .AddScheme<TwinJwtSchemeOptions, TwinJwtHandler>(TwinJwtHandler.SchemeName, null)
            .AddCookie(CookieScheme, c =>
            {
                c.Cookie.Name = "OilGas.TwinHub";
                c.Cookie.HttpOnly = true;
                c.Cookie.SameSite = SameSiteMode.Strict;
                c.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                c.LoginPath = "/login";
                c.LogoutPath = "/logout";
                c.AccessDeniedPath = "/denied";
                c.ExpireTimeSpan = o.Auth.CookieLifetime;
                c.SlidingExpiration = true;
                c.Events.OnRedirectToLogin = ctx => Redirect(ctx, 401);
                c.Events.OnRedirectToAccessDenied = ctx => Redirect(ctx, 403);
                c.Events.OnValidatePrincipal = async ctx =>
                {
                    // the user store is authoritative: disabled/deleted users are signed out, role changes apply
                    var name = ctx.Principal?.Identity?.Name;
                    var u = name is null ? null : ctx.HttpContext.RequestServices.GetRequiredService<UserStore>().Find(name);
                    if (u is null || u.Disabled)
                    {
                        ctx.RejectPrincipal();
                        await ctx.HttpContext.SignOutAsync(CookieScheme);
                        return;
                    }
                    var actor = TwinActor.FromPrincipal(ctx.Principal);
                    if (actor?.Role != u.Role)
                    {
                        ctx.ReplacePrincipal(TwinClaims.CreatePrincipal(u.UserName, u.Role, CookieScheme));
                        ctx.ShouldRenew = true;
                    }
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(TwinPolicies.View, p => p.RequireAuthenticatedUser().RequireRole(TwinPolicies.RolesAtLeast(TwinRole.Viewer)))
            .AddPolicy(TwinPolicies.Operate, p => p.RequireAuthenticatedUser().RequireRole(TwinPolicies.RolesAtLeast(TwinRole.Operator)))
            .AddPolicy(TwinPolicies.Engineer, p => p.RequireAuthenticatedUser().RequireRole(TwinPolicies.RolesAtLeast(TwinRole.Engineer)))
            .AddPolicy(TwinPolicies.Admin, p => p.RequireAuthenticatedUser().RequireRole(TwinPolicies.RolesAtLeast(TwinRole.Admin)));
        return builder;
    }

    private static Task Redirect(RedirectContext<CookieAuthenticationOptions> ctx, int status)
    {
        if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/hubs"))
        {
            ctx.Response.StatusCode = status;
            return Task.CompletedTask;
        }
        ctx.Response.Redirect(ctx.RedirectUri);
        return Task.CompletedTask;
    }

    /// <summary>JSON settings shared by the REST API and the hub (enums as strings, NaN tolerated).</summary>
    public static void ConfigureJson(JsonSerializerOptions j)
    {
        j.NumberHandling |= JsonNumberHandling.AllowNamedFloatingPointLiterals;
        if (!j.Converters.OfType<JsonStringEnumConverter>().Any()) j.Converters.Add(new JsonStringEnumConverter());
    }

    /// <summary>Map the REST API, the SignalR hub, health checks and the OpenAPI document. Call after UseAuthentication/UseAuthorization.</summary>
    public static WebApplication MapTwinServer(this WebApplication app)
    {
        var tokens = app.Services.GetRequiredService<JwtTokenService>();
        if (tokens.KeyWasGenerated)
            app.Logger.LogWarning("TwinServer:Auth:SigningKey is not configured: using a random per-process key (bearer tokens are invalidated by a restart).");
        if (app.Services.GetRequiredService<IOptions<TwinServerOptions>>().Value.Auth.SeedDemoUsers)
            app.Logger.LogWarning("TwinServer demo users are enabled (see docs/en/TwinHub.md); disable Auth:SeedDemoUsers and change passwords outside a lab.");

        app.MapTwinApi();
        app.MapHub<TwinHub>(TwinHub.Path);
        app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = WriteHealth }).AllowAnonymous();
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapTwinOpenApi();
        return app;
    }

    /// <summary>
    /// Sign a user into the HMI cookie. When called on the login path the cookie handler itself redirects, so pass the
    /// (already validated, local) <paramref name="redirectUri"/> here.
    /// </summary>
    public static Task SignInHmiAsync(this HttpContext ctx, UserInfo user, string? redirectUri = null) =>
        ctx.SignInAsync(CookieScheme, TwinClaims.CreatePrincipal(user.UserName, user.Role, CookieScheme),
            new AuthenticationProperties { IsPersistent = false, RedirectUri = redirectUri });

    private static Task WriteHealth(HttpContext ctx, HealthReport report)
    {
        ctx.Response.ContentType = "application/json";
        var body = new
        {
            status = report.Status.ToString(),
            duration = report.TotalDuration.TotalMilliseconds,
            checks = report.Entries.ToDictionary(e => e.Key, e => new
            {
                status = e.Value.Status.ToString(),
                description = e.Value.Description,
                data = e.Value.Data.ToDictionary(d => d.Key, d => d.Value?.ToString()),
            }),
        };
        return ctx.Response.WriteAsync(JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
    }
}
