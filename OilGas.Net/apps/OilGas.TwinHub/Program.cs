using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using OilGas.TwinHub.Components;
using OilGas.TwinHub.Components.Pages;
using OilGas.TwinServer;
using OilGas.TwinServer.Security;

// OilGas.Net TwinHub — hosted multi-field digital twin: REST API + SignalR + role-based Blazor HMI.
// Made by Gravicode Studios, led by Kang Fadhil.
var builder = WebApplication.CreateBuilder(args);
builder.AddTwinServer();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();

var app = builder.Build();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapTwinServer();

// HMI sign-out (form post with antiforgery token)
app.MapPost("/logout", async (HttpContext ctx, [FromForm] string? returnUrl, AuditTrail audit) =>
{
    var actor = TwinActor.FromPrincipal(ctx.User);
    if (actor is not null) audit.Record(actor, null, null, "auth.logout", actor.Name, "HMI sign-out");
    await ctx.SignOutAsync(TwinServerExtensions.CookieScheme);
    return Results.LocalRedirect("/login");
});

// Development-only auto-login for screenshots/demos: needs ASPNETCORE_ENVIRONMENT=Development AND
// TwinHub:EnableDevAutoLogin=true, and only answers loopback requests. Never enable it on a shared host.
if (app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("TwinHub:EnableDevAutoLogin"))
{
    app.Logger.LogWarning("TwinHub dev auto-login is ENABLED (/account/dev-login, loopback only).");
    app.MapGet("/account/dev-login", async (HttpContext ctx, string user, string? returnUrl, UserStore users, AuditTrail audit) =>
    {
        if (ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip)) return Results.NotFound();
        var u = users.Find(user);
        if (u is null || u.Disabled) return Results.NotFound();
        await ctx.SignInHmiAsync(u);
        audit.Record(u.UserName, u.Role.ToString(), null, null, "auth.dev-login", u.UserName, "development auto-login");
        return Results.LocalRedirect(Login.SafeReturnUrl(returnUrl));
    }).AllowAnonymous();
}

app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
