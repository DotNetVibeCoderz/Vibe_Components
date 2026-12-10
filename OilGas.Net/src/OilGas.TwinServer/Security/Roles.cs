using System.Security.Claims;

namespace OilGas.TwinServer.Security;

/// <summary>HMI / API roles, ordered by authority (each role includes the rights of the roles below it).</summary>
public enum TwinRole : byte
{
    /// <summary>Read-only: fields, snapshots, trends, alarms, work orders.</summary>
    Viewer = 0,
    /// <summary>+ acknowledge / shelve alarms, write set-points inside the safety envelope, ask the operations agent.</summary>
    Operator = 1,
    /// <summary>+ envelope limits, permissive, manual overrides, autonomy mode, work orders, audit trail.</summary>
    Engineer = 2,
    /// <summary>+ users, fault injection, field start/stop.</summary>
    Admin = 3,
}

/// <summary>Authorization policy names and helpers.</summary>
public static class TwinPolicies
{
    public const string View = "twin.view";
    public const string Operate = "twin.operate";
    public const string Engineer = "twin.engineer";
    public const string Admin = "twin.admin";

    /// <summary>Policy name requiring at least <paramref name="role"/>.</summary>
    public static string For(TwinRole role) => role switch
    {
        TwinRole.Admin => Admin,
        TwinRole.Engineer => Engineer,
        TwinRole.Operator => Operate,
        _ => View,
    };

    /// <summary>Role names that satisfy "at least <paramref name="minimum"/>".</summary>
    public static string[] RolesAtLeast(TwinRole minimum) =>
        [.. Enum.GetValues<TwinRole>().Where(r => r >= minimum).Select(r => r.ToString())];
}

/// <summary>The authenticated user performing an operation (used for authorization checks and the audit trail).</summary>
/// <param name="Name">User name.</param>
/// <param name="Role">Role.</param>
public sealed record TwinActor(string Name, TwinRole Role)
{
    /// <summary>System actor for internal operations (never exposed through the API).</summary>
    public static TwinActor System { get; } = new("system", TwinRole.Admin);

    /// <summary>True when the actor has at least <paramref name="role"/>.</summary>
    public bool Has(TwinRole role) => Role >= role;

    /// <summary>Throw <see cref="TwinForbiddenException"/> unless the actor has at least <paramref name="role"/>.</summary>
    public void Demand(TwinRole role, string action)
    {
        if (!Has(role)) throw new TwinForbiddenException($"'{action}' requires the {role} role (user '{Name}' is {Role}).");
    }

    /// <summary>Build from an authenticated principal (highest role claim wins); null when not authenticated.</summary>
    public static TwinActor? FromPrincipal(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true || string.IsNullOrEmpty(user.Identity.Name)) return null;
        TwinRole? best = null;
        foreach (var c in user.FindAll(ClaimTypes.Role))
            if (Enum.TryParse<TwinRole>(c.Value, true, out var r) && (best is null || r > best)) best = r;
        return best is null ? null : new TwinActor(user.Identity.Name, best.Value);
    }
}

/// <summary>Raised when an actor lacks the role an operation needs (mapped to HTTP 403).</summary>
public sealed class TwinForbiddenException(string message) : Exception(message);
