using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OilGas.AssetManagement;
using OilGas.Autonomy.Agents;
using OilGas.Autonomy.Safety;
using OilGas.DigitalTwin;
using OilGas.Historian;
using OilGas.TwinServer.Hosting;
using OilGas.TwinServer.Security;

namespace OilGas.TwinServer.Api;

/// <summary>REST minimal API of the twin server (<c>/api/...</c>). Every endpoint carries an authorization policy.</summary>
public static class TwinApi
{
    /// <summary>Map all endpoints.</summary>
    public static IEndpointRouteBuilder MapTwinApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").AddEndpointFilter(MapErrors).WithTags("TwinServer");

        // ---------------------------------------------------------------- auth
        api.MapPost("/auth/token", (TokenRequest req, UserStore users, JwtTokenService tokens, AuditTrail audit) =>
        {
            var result = users.SignIn(req.UserName ?? "", req.Password ?? "", out var user);
            if (result != SignInResult.Success || user is null)
            {
                audit.Record(req.UserName ?? "?", "-", null, null, "auth.token", req.UserName ?? "?", result.ToString(), false);
                return Results.Problem(result == SignInResult.LockedOut ? "Too many failed attempts; try again later." : "Invalid user name or password.",
                    statusCode: result == SignInResult.LockedOut ? 429 : 401);
            }
            audit.Record(user.UserName, user.Role.ToString(), null, null, "auth.token", user.UserName, "bearer token issued");
            return Results.Ok(tokens.Issue(user.UserName, user.Role));
        }).AllowAnonymous().WithSummary("Exchange user name + password for an HS256 bearer token");

        api.MapGet("/me", (HttpContext ctx) => Actor(ctx)).RequireAuthorization(TwinPolicies.View).WithSummary("Current user and role");

        // ---------------------------------------------------------------- fields (Viewer)
        var view = api.MapGroup("/fields").RequireAuthorization(TwinPolicies.View);
        view.MapGet("/", (FieldRegistry r) => r.Fields.Select(f => f.GetSummary())).WithSummary("List hosted fields with status and headline KPIs");
        view.MapGet("/{id}", (string id, FieldRegistry r) => Field(r, id).GetSummary()).WithSummary("Field summary");
        view.MapGet("/{id}/snapshot", (string id, FieldRegistry r) =>
        {
            var f = Field(r, id);
            return f.Latest is { } s ? Results.Ok(s) : Results.Ok(f.BuildSnapshot());
        }).WithSummary("Latest snapshot: KPIs, wells, alarms, anomalies, work orders, models, alerts");
        view.MapGet("/{id}/tags", (string id, FieldRegistry r) => Field(r, id).GetTags()).WithSummary("SCADA tags with current values");
        view.MapGet("/{id}/tags/{tag}/history", (string id, string tag, DateTime? from, DateTime? to, int? pixels, string? aggregate, double? intervalSeconds, FieldRegistry r) =>
        {
            HistorianAggregate? agg = null;
            if (!string.IsNullOrWhiteSpace(aggregate))
                agg = Enum.TryParse<HistorianAggregate>(aggregate, true, out var a) ? a : throw new ArgumentException($"Unknown aggregate '{aggregate}' ({string.Join(", ", Enum.GetNames<HistorianAggregate>())}).");
            return Field(r, id).GetHistory(tag, Utc(from), Utc(to), pixels ?? 600, agg, intervalSeconds is > 0 ? TimeSpan.FromSeconds(intervalSeconds.Value) : null);
        }).WithSummary("Tag history from the historian (ReadPlot, or ReadAggregates with ?aggregate=Average&intervalSeconds=60)");
        view.MapGet("/{id}/alarms", (string id, bool? includeShelved, FieldRegistry r) =>
        {
            var al = Field(r, id).Runtime.Alarms;
            var list = al.ActiveAlarms.AsEnumerable();
            if (includeShelved == true) list = list.Concat(al.ShelvedAlarms);
            return list.Select(AlarmDto.From);
        }).WithSummary("Annunciated alarms (ISA-18.2), optionally with shelved ones");
        view.MapGet("/{id}/alarms/journal", (string id, int? take, FieldRegistry r) =>
            Field(r, id).Runtime.Alarms.History.Reverse().Take(Math.Clamp(take ?? 200, 1, 5000)).Select(s => AlarmEventDto.From(id, s)))
            .WithSummary("Alarm journal, newest first (acknowledgements carry the user name in the audit trail)");
        view.MapGet("/{id}/envelope", (string id, FieldRegistry r) => Field(r, id).GetEnvelope()).WithSummary("Safety envelope: limits, interlocks, overrides, permissive");
        view.MapGet("/{id}/workorders", (string id, FieldRegistry r) =>
            Field(r, id).Runtime.WorkOrders.All.OrderByDescending(w => w.CreatedAt).Select(WorkOrderDto.From)).WithSummary("Work orders");
        view.MapPost("/{id}/setpoints/preview", (string id, SetpointRequest req, HttpContext ctx, FieldRegistry r) =>
            Field(r, id).PreviewSetpoint(Actor(ctx), req.Tag, req.Value, ParseMode(req.Mode))).WithSummary("What-if: guard verdict for a set-point without writing it");

        // ---------------------------------------------------------------- operator
        var op = api.MapGroup("/fields/{id}").RequireAuthorization(TwinPolicies.Operate);
        op.MapPost("/alarms/ack-all", (string id, HttpContext ctx, FieldRegistry r) =>
            Results.Ok(new { acknowledged = Field(r, id).AcknowledgeAll(Actor(ctx)) })).WithSummary("Acknowledge all alarms");
        op.MapPost("/alarms/{alarmId}/ack", (string id, string alarmId, HttpContext ctx, FieldRegistry r) =>
            Field(r, id).AcknowledgeAlarm(Actor(ctx), alarmId) ? Results.Ok(new { acknowledged = true, alarmId })
                : Results.Problem($"Alarm '{alarmId}' is unknown or does not need acknowledgement.", statusCode: 409)).WithSummary("Acknowledge an alarm (id is URL-encoded, e.g. WELL-01.ESP.TEMP%23Hi)");
        op.MapPost("/alarms/{alarmId}/shelve", (string id, string alarmId, ShelveRequest req, HttpContext ctx, FieldRegistry r) =>
            Field(r, id).ShelveAlarm(Actor(ctx), alarmId, TimeSpan.FromMinutes(req.Minutes), req.Reason) ? Results.Ok(new { shelved = true, alarmId })
                : Results.NotFound()).WithSummary("Shelve an alarm (max 24 h)");
        op.MapPost("/alarms/{alarmId}/unshelve", (string id, string alarmId, HttpContext ctx, FieldRegistry r) =>
            Field(r, id).UnshelveAlarm(Actor(ctx), alarmId) ? Results.Ok(new { unshelved = true, alarmId }) : Results.Problem("Alarm is not shelved.", statusCode: 409))
            .WithSummary("Return a shelved alarm to service");
        op.MapPost("/setpoints", async (string id, SetpointRequest req, HttpContext ctx, FieldRegistry r) =>
        {
            var d = await Field(r, id).WriteSetpointAsync(Actor(ctx), req.Tag, req.Value, ParseMode(req.Mode), req.Reason, ctx.RequestAborted);
            return d.Allowed ? Results.Ok(d) : Results.UnprocessableEntity(d);
        }).WithSummary("Write a set-point through ActionGuard + SafetyEnvelope (422 with the guard reasons when rejected); audited");
        op.MapPost("/agent/ask", async (string id, AgentAskRequest req, HttpContext ctx, FieldRegistry r) =>
            await Field(r, id).AskAgentAsync(Actor(ctx), req.Question, ctx.RequestAborted)).WithSummary("Ask the LLM operations agent (needs OILGAS_LLM_*)");

        // ---------------------------------------------------------------- engineer
        var eng = api.MapGroup("/fields/{id}").RequireAuthorization(TwinPolicies.Engineer);
        eng.MapPut("/envelope/permissive", (string id, PermissiveRequest req, HttpContext ctx, FieldRegistry r) =>
        {
            Field(r, id).SetPermissive(Actor(ctx), req.Permissive);
            return Results.NoContent();
        }).WithSummary("Grant / revoke the automation permissive");
        eng.MapPut("/envelope/constraints/{tag}", (string id, string tag, ConstraintUpdateRequest req, HttpContext ctx, FieldRegistry r) =>
            Field(r, id).UpdateConstraint(Actor(ctx), tag, req.Min, req.Max, req.MaxStep)).WithSummary("Change set-point limits / max step");
        eng.MapPost("/envelope/overrides/{assetOrTag}", (string id, string assetOrTag, OverrideRequest req, HttpContext ctx, FieldRegistry r) =>
        {
            Field(r, id).SetOverride(Actor(ctx), assetOrTag, req.Reason);
            return Results.NoContent();
        }).WithSummary("Put an asset or tag under manual override");
        eng.MapDelete("/envelope/overrides/{assetOrTag}", (string id, string assetOrTag, HttpContext ctx, FieldRegistry r) =>
            Field(r, id).ClearOverride(Actor(ctx), assetOrTag) ? Results.NoContent() : Results.NotFound()).WithSummary("Release a manual override");
        eng.MapPut("/autonomy", (string id, AutonomyModeRequest req, HttpContext ctx, FieldRegistry r) =>
        {
            var mode = Enum.TryParse<AutonomyMode>(req.Mode, true, out var m) ? m : throw new ArgumentException($"Mode must be one of {string.Join(", ", Enum.GetNames<AutonomyMode>())}.");
            Field(r, id).SetAutonomyMode(Actor(ctx), mode);
            return Results.Ok(new { mode = mode.ToString() });
        }).WithSummary("Set the operations-agent autonomy mode (Advisory, SupervisedAutonomous, Autonomous)");
        eng.MapPost("/workorders", (string id, WorkOrderCreateRequest req, HttpContext ctx, FieldRegistry r) =>
        {
            var type = ParseEnum<WorkOrderType>(req.Type, WorkOrderType.Corrective);
            var prio = ParseEnum<WorkOrderPriority>(req.Priority, WorkOrderPriority.Medium);
            var wo = Field(r, id).CreateWorkOrder(Actor(ctx), req.AssetId, req.Title, type, prio, req.Description);
            return Results.Created($"/api/fields/{id}/workorders/{wo.Id}", wo);
        }).WithSummary("Create a work order");
        eng.MapPost("/workorders/{woId}/transition", (string id, string woId, WorkOrderTransitionRequest req, HttpContext ctx, FieldRegistry r) =>
            Field(r, id).TransitionWorkOrder(Actor(ctx), woId, ParseEnum<WorkOrderStatus>(req.Status, null))).WithSummary("Move a work order to a new status");
        api.MapGet("/audit", (string? field, string? action, string? user, int? take, AuditTrail audit) =>
            audit.Query(field, action, user, Math.Clamp(take ?? 200, 1, 5000))).RequireAuthorization(TwinPolicies.Engineer).WithSummary("Audit trail, newest first");

        // ---------------------------------------------------------------- admin
        var adm = api.MapGroup("/fields/{id}").RequireAuthorization(TwinPolicies.Admin);
        adm.MapPost("/faults", (string id, FaultRequest req, HttpContext ctx, FieldRegistry r) =>
        {
            Field(r, id).InjectFault(Actor(ctx), ParseEnum<DemoScenario>(req.Scenario, null), req.Target, req.Severity);
            return Results.Accepted();
        }).WithSummary("Inject a simulated fault (demo/simulator fields only)");
        adm.MapDelete("/faults", (string id, HttpContext ctx, FieldRegistry r) =>
        {
            Field(r, id).ClearFaults(Actor(ctx));
            return Results.NoContent();
        }).WithSummary("Clear injected faults");
        adm.MapPost("/start", async (string id, HttpContext ctx, FieldRegistry r) =>
        {
            var f = Field(r, id);
            await f.StartAsync(Actor(ctx), ctx.RequestAborted);
            return f.GetSummary();
        }).WithSummary("Start a field");
        adm.MapPost("/stop", async (string id, HttpContext ctx, FieldRegistry r) =>
        {
            var f = Field(r, id);
            await f.StopAsync(Actor(ctx), ctx.RequestAborted);
            return f.GetSummary();
        }).WithSummary("Stop a field gracefully");

        var users = api.MapGroup("/users").RequireAuthorization(TwinPolicies.Admin);
        users.MapGet("/", (UserStore s) => s.All).WithSummary("List users");
        users.MapPost("/", (UserCreateRequest req, HttpContext ctx, UserStore s, AuditTrail audit) =>
        {
            var u = s.Create(req.UserName, req.Password, ParseEnum<TwinRole>(req.Role, null), req.DisplayName);
            audit.Record(Actor(ctx), null, null, "user.create", u.UserName, $"role {u.Role}");
            return Results.Created($"/api/users/{u.UserName}", u);
        }).WithSummary("Create a user");
        users.MapPut("/{userName}", (string userName, UserUpdateRequest req, HttpContext ctx, UserStore s, AuditTrail audit) =>
        {
            var u = s.Update(userName, req.Role is null ? null : ParseEnum<TwinRole>(req.Role, null), req.Password, req.Disabled, req.DisplayName);
            audit.Record(Actor(ctx), null, null, "user.update", userName,
                string.Join(", ", new[] { req.Role is null ? null : $"role {u.Role}", req.Password is null ? null : "password reset", req.Disabled is null ? null : (u.Disabled ? "disabled" : "enabled") }.Where(x => x is not null)));
            return u;
        }).WithSummary("Change role, reset password, enable/disable");
        users.MapDelete("/{userName}", (string userName, HttpContext ctx, UserStore s, AuditTrail audit) =>
        {
            if (!s.Delete(userName)) return Results.NotFound();
            audit.Record(Actor(ctx), null, null, "user.delete", userName, "deleted");
            return Results.NoContent();
        }).WithSummary("Delete a user");

        return app;
    }

    private static async ValueTask<object?> MapErrors(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        try { return await next(ctx); }
        catch (TwinForbiddenException ex) { return Results.Problem(ex.Message, statusCode: 403); }
        catch (KeyNotFoundException ex) { return Results.Problem(ex.Message, statusCode: 404); }
        catch (NotSupportedException ex) { return Results.Problem(ex.Message, statusCode: 409); }
        catch (ArgumentException ex) { return Results.Problem(ex.Message, statusCode: 400); }
        catch (InvalidOperationException ex) { return Results.Problem(ex.Message, statusCode: 409); }
    }

    private static FieldHost Field(FieldRegistry r, string id) => r.Find(id) ?? throw new KeyNotFoundException($"Unknown field '{id}'.");

    private static TwinActor Actor(HttpContext ctx) => TwinActor.FromPrincipal(ctx.User) ?? throw new TwinForbiddenException("No TwinHub role on this principal.");

    private static GuardMode ParseMode(string? mode) => string.IsNullOrWhiteSpace(mode) ? GuardMode.Check : ParseEnum<GuardMode>(mode, null);

    private static DateTime? Utc(DateTime? t) => t is { } v ? (v.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : v.ToUniversalTime()) : null;

    private static T ParseEnum<T>(string? text, T? fallback) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(text))
            return fallback ?? throw new ArgumentException($"A {typeof(T).Name} value is required ({string.Join(", ", Enum.GetNames<T>())}).");
        if (Enum.TryParse<T>(text, true, out var v) && Enum.IsDefined(v) && !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return v;
        throw new ArgumentException($"'{text}' is not a valid {typeof(T).Name} ({string.Join(", ", Enum.GetNames<T>())}).");
    }
}
