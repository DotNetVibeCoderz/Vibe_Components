using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace OilGas.TwinServer.Security;

/// <summary>An issued bearer token.</summary>
public sealed record IssuedToken(string AccessToken, DateTime ExpiresAt, string UserName, TwinRole Role)
{
    public string TokenType => "Bearer";
}

/// <summary>
/// Minimal HS256 JSON Web Token issuer/validator (RFC 7519 compact form, no external packages). Claims:
/// <c>sub</c>, <c>name</c>, <c>role</c>, <c>iss</c>, <c>aud</c>, <c>iat</c>, <c>nbf</c>, <c>exp</c>, <c>jti</c>.
/// Validation checks the algorithm header, signature (constant-time), issuer, audience and lifetime (30 s skew).
/// </summary>
public sealed class JwtTokenService
{
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(30);
    private readonly byte[] _key;

    public JwtTokenService(TwinAuthOptions options)
    {
        Options = options;
        _key = ResolveKey(options.SigningKey, out bool generated);
        KeyWasGenerated = generated;
    }

    public TwinAuthOptions Options { get; }

    /// <summary>True when no key was configured and a random per-process key is used.</summary>
    public bool KeyWasGenerated { get; }

    /// <summary>Clock (overridable for tests).</summary>
    public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    private static byte[] ResolveKey(string? configured, out bool generated)
    {
        generated = false;
        if (string.IsNullOrWhiteSpace(configured))
        {
            generated = true;
            return RandomNumberGenerator.GetBytes(64);
        }
        var key = configured.StartsWith("base64:", StringComparison.Ordinal) ? Convert.FromBase64String(configured[7..]) : Encoding.UTF8.GetBytes(configured);
        if (key.Length < 32) throw new InvalidOperationException("TwinServer:Auth:SigningKey must be at least 32 bytes (256 bits) for HS256.");
        return key;
    }

    /// <summary>Issue a token for a user.</summary>
    public IssuedToken Issue(string userName, TwinRole role, TimeSpan? lifetime = null)
    {
        var now = Clock();
        var exp = now + (lifetime ?? Options.TokenLifetime);
        var header = """{"alg":"HS256","typ":"JWT"}""";
        var payload = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["sub"] = userName,
            ["name"] = userName,
            ["role"] = role.ToString(),
            ["iss"] = Options.Issuer,
            ["aud"] = Options.Audience,
            ["iat"] = ToUnix(now),
            ["nbf"] = ToUnix(now),
            ["exp"] = ToUnix(exp),
            ["jti"] = Guid.NewGuid().ToString("N"),
        });
        var signingInput = B64(Encoding.UTF8.GetBytes(header)) + "." + B64(Encoding.UTF8.GetBytes(payload));
        var sig = HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(signingInput));
        return new IssuedToken(signingInput + "." + B64(sig), exp, userName, role);
    }

    /// <summary>Validate a token; returns the principal or null (with a reason).</summary>
    public ClaimsPrincipal? Validate(string token, string authenticationType, out string? failure)
    {
        failure = null;
        var parts = token.Split('.');
        if (parts.Length != 3) { failure = "malformed token"; return null; }
        try
        {
            using var header = JsonDocument.Parse(FromB64(parts[0]));
            if (!header.RootElement.TryGetProperty("alg", out var alg) || alg.GetString() != "HS256") { failure = "unsupported algorithm"; return null; }
            var expected = HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]));
            if (!CryptographicOperations.FixedTimeEquals(expected, FromB64(parts[2]))) { failure = "invalid signature"; return null; }
            using var payload = JsonDocument.Parse(FromB64(parts[1]));
            var p = payload.RootElement;
            if (Str(p, "iss") != Options.Issuer) { failure = "invalid issuer"; return null; }
            if (Str(p, "aud") != Options.Audience) { failure = "invalid audience"; return null; }
            var now = Clock();
            if (!p.TryGetProperty("exp", out var expEl) || FromUnix(expEl.GetInt64()) + Skew < now) { failure = "token expired"; return null; }
            if (p.TryGetProperty("nbf", out var nbfEl) && FromUnix(nbfEl.GetInt64()) - Skew > now) { failure = "token not yet valid"; return null; }
            var name = Str(p, "sub");
            var role = Str(p, "role");
            if (string.IsNullOrEmpty(name) || !Enum.TryParse<TwinRole>(role, out var r)) { failure = "missing subject or role"; return null; }
            var id = new ClaimsIdentity(
                [new Claim(ClaimTypes.Name, name), new Claim(ClaimTypes.NameIdentifier, name), new Claim(ClaimTypes.Role, r.ToString())],
                authenticationType, ClaimTypes.Name, ClaimTypes.Role);
            return new ClaimsPrincipal(id);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            failure = "malformed token";
            return null;
        }
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static long ToUnix(DateTime t) => new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)).ToUnixTimeSeconds();
    private static DateTime FromUnix(long s) => DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime;
    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

/// <summary>Claims helpers shared by the bearer and cookie schemes.</summary>
public static class TwinClaims
{
    /// <summary>Principal with name + role claims.</summary>
    public static ClaimsPrincipal CreatePrincipal(string userName, TwinRole role, string authenticationType) =>
        new(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, userName), new Claim(ClaimTypes.NameIdentifier, userName), new Claim(ClaimTypes.Role, role.ToString())],
            authenticationType, ClaimTypes.Name, ClaimTypes.Role));
}

/// <summary>Options of the <see cref="TwinJwtHandler"/> scheme.</summary>
public sealed class TwinJwtSchemeOptions : AuthenticationSchemeOptions;

/// <summary>
/// Authentication handler for <c>Authorization: Bearer &lt;jwt&gt;</c>; for SignalR hub requests under <c>/hubs</c> the
/// token may also come from the <c>access_token</c> query parameter (browsers cannot set headers on WebSockets).
/// </summary>
public sealed class TwinJwtHandler(IOptionsMonitor<TwinJwtSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, JwtTokenService tokens, UserStore users)
    : AuthenticationHandler<TwinJwtSchemeOptions>(options, logger, encoder)
{
    /// <summary>Scheme name.</summary>
    public const string SchemeName = "TwinJwt";

    /// <summary>Extract a bearer token from the request (header, or <c>access_token</c> on hub paths).</summary>
    public static string? GetToken(Microsoft.AspNetCore.Http.HttpRequest request)
    {
        string? auth = request.Headers.Authorization;
        if (auth is not null && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return auth[7..].Trim();
        if (request.Path.StartsWithSegments("/hubs") && request.Query.TryGetValue("access_token", out var q) && !string.IsNullOrEmpty(q)) return q.ToString();
        return null;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = GetToken(Request);
        if (token is null) return Task.FromResult(AuthenticateResult.NoResult());
        var principal = tokens.Validate(token, SchemeName, out var failure);
        if (principal is null) return Task.FromResult(AuthenticateResult.Fail(failure ?? "invalid token"));
        // the user store is authoritative: deleted/disabled users lose access and role changes apply immediately
        var stored = users.Find(principal.Identity!.Name!);
        if (stored is null || stored.Disabled) return Task.FromResult(AuthenticateResult.Fail("user no longer active"));
        principal = TwinClaims.CreatePrincipal(stored.UserName, stored.Role, SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }
}
