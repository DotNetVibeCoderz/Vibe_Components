using System.Security.Claims;
using OilGas.TwinServer.Security;

namespace OilGas.TwinServer.Tests;

public sealed class SecurityTests
{
    private static TwinAuthOptions Opts => new() { SigningKey = TwinTestServer.SigningKey };

    [Fact]
    public void Jwt_RoundTrips_AndRejectsWrongKeyAndExpiry()
    {
        var svc = new JwtTokenService(Opts);
        var t = svc.Issue("alice", TwinRole.Engineer);
        var p = svc.Validate(t.AccessToken, "test", out var failure);
        Assert.Null(failure);
        Assert.Equal("alice", p!.Identity!.Name);
        Assert.True(p.IsInRole("Engineer"));

        var other = new JwtTokenService(new TwinAuthOptions { SigningKey = "another-signing-key-0123456789abcdef-xyz" });
        Assert.Null(other.Validate(t.AccessToken, "test", out failure));
        Assert.Equal("invalid signature", failure);

        var past = new JwtTokenService(Opts) { Clock = () => DateTime.UtcNow.AddHours(-10) };
        Assert.Null(svc.Validate(past.Issue("bob", TwinRole.Viewer).AccessToken, "test", out failure));
        Assert.Equal("token expired", failure);

        var wrongAud = new JwtTokenService(new TwinAuthOptions { SigningKey = TwinTestServer.SigningKey, Audience = "other" });
        Assert.Null(svc.Validate(wrongAud.Issue("bob", TwinRole.Viewer).AccessToken, "test", out failure));
        Assert.Equal("invalid audience", failure);
        Assert.Null(svc.Validate("not-a-token", "test", out _));
    }

    [Fact]
    public void Jwt_ShortKeyIsRefused() =>
        Assert.Throws<InvalidOperationException>(() => new JwtTokenService(new TwinAuthOptions { SigningKey = "short" }));

    [Fact]
    public void PasswordHash_VerifiesAndUsesSalt()
    {
        var h1 = PasswordHashing.Hash("Secret#123", 1000);
        var h2 = PasswordHashing.Hash("Secret#123", 1000);
        Assert.NotEqual(h1, h2);
        Assert.StartsWith("PBKDF2-SHA256$1000$", h1);
        Assert.True(PasswordHashing.Verify("Secret#123", h1));
        Assert.False(PasswordHashing.Verify("Secret#124", h1));
        Assert.False(PasswordHashing.Verify("Secret#123", "garbage"));
    }

    [Fact]
    public void UserStore_SeedsHashedUsers_LocksOutAndProtectsLastAdmin()
    {
        var path = Path.Combine(Path.GetTempPath(), $"users-{Guid.NewGuid():N}.json");
        try
        {
            var store = new UserStore(path, seedDemoUsers: true, maxFailedLogins: 3, hashIterations: 1000);
            Assert.Equal(4, store.All.Count);
            var json = File.ReadAllText(path);
            Assert.DoesNotContain("Operator#2026", json);
            Assert.Contains("PBKDF2-SHA256", json);

            Assert.Equal(SignInResult.Success, store.SignIn("operator", "Operator#2026", out var u));
            Assert.Equal(TwinRole.Operator, u!.Role);
            for (int i = 0; i < 3; i++) Assert.Equal(SignInResult.InvalidCredentials, store.SignIn("operator", "bad", out _));
            Assert.Equal(SignInResult.LockedOut, store.SignIn("operator", "Operator#2026", out _));

            Assert.Throws<InvalidOperationException>(() => store.Update("admin", role: TwinRole.Viewer));
            Assert.Throws<ArgumentException>(() => store.Create("x y", "longenough1", TwinRole.Viewer));
            Assert.Throws<ArgumentException>(() => store.Create("short", "short", TwinRole.Viewer));

            var reloaded = new UserStore(path, seedDemoUsers: true, hashIterations: 1000);
            Assert.Equal(4, reloaded.All.Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Actor_TakesHighestRole_AndDemandThrows()
    {
        var p = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "x"), new Claim(ClaimTypes.Role, "Viewer"), new Claim(ClaimTypes.Role, "Engineer")], "t"));
        var a = TwinActor.FromPrincipal(p)!;
        Assert.Equal(TwinRole.Engineer, a.Role);
        a.Demand(TwinRole.Operator, "x");
        Assert.Throws<TwinForbiddenException>(() => a.Demand(TwinRole.Admin, "x"));
        Assert.Null(TwinActor.FromPrincipal(new ClaimsPrincipal(new ClaimsIdentity())));
        Assert.Equal(["Engineer", "Admin"], TwinPolicies.RolesAtLeast(TwinRole.Engineer));
    }
}
