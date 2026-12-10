using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace OilGas.SCADA.OpcUa;

/// <summary>Well-known role names (IEC 62541-3 §4.9 well-known roles + the oilfield Operator/Engineer split).</summary>
public static class OpcUaRoles
{
    public const string Anonymous = "Anonymous";
    public const string AuthenticatedUser = "AuthenticatedUser";
    public const string Observer = "Observer";
    public const string Operator = "Operator";
    public const string Engineer = "Engineer";
    public const string SecurityAdmin = "SecurityAdmin";
}

/// <summary>The user a server session runs as, with its role claims.</summary>
public sealed record OpcUaUserIdentity(string Name, UaUserTokenType TokenType, IReadOnlySet<string> Roles)
{
    public static OpcUaUserIdentity Anonymous { get; } = new("anonymous", UaUserTokenType.Anonymous, new HashSet<string>(StringComparer.Ordinal) { OpcUaRoles.Anonymous });

    public bool IsInRole(string role) => Roles.Contains(role);
}

/// <summary>Server-side authentication of user identity tokens (UserName and X.509).</summary>
public interface IUserValidator
{
    /// <summary>Return the identity for valid credentials, or null to reject them (BadUserAccessDenied).</summary>
    OpcUaUserIdentity? ValidateUserName(string userName, string password);

    /// <summary>Return the identity for an X.509 user certificate whose possession was already proven, or null to reject it.</summary>
    OpcUaUserIdentity? ValidateCertificate(X509Certificate2 certificate);
}

/// <summary>
/// In-memory <see cref="IUserValidator"/>: user names with salted PBKDF2-SHA256 password hashes and roles, plus X.509 user
/// certificates (by thumbprint) mapped to a name and roles.
/// </summary>
public sealed class InMemoryUserValidator : IUserValidator
{
    private const int Iterations = 100_000;
    private readonly Dictionary<string, (byte[] Salt, byte[] Hash, string[] Roles)> _users = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Name, string[] Roles)> _certs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Add (or replace) a user; every authenticated user also gets <see cref="OpcUaRoles.AuthenticatedUser"/>.</summary>
    public InMemoryUserValidator AddUser(string userName, string password, params string[] roles)
    {
        ArgumentException.ThrowIfNullOrEmpty(userName);
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);
        lock (_users) _users[userName] = (salt, hash, roles);
        return this;
    }

    /// <summary>Map an X.509 user certificate to a user name and roles.</summary>
    public InMemoryUserValidator AddCertificate(X509Certificate2 certificate, string userName, params string[] roles)
    {
        lock (_certs) _certs[certificate.Thumbprint] = (userName, roles);
        return this;
    }

    public OpcUaUserIdentity? ValidateUserName(string userName, string password)
    {
        (byte[] Salt, byte[] Hash, string[] Roles) u;
        bool found;
        lock (_users) found = _users.TryGetValue(userName, out u);
        // Hash even for unknown users so timing does not reveal which names exist.
        var salt = found ? u.Salt : new byte[16];
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);
        if (!found || !CryptographicOperations.FixedTimeEquals(hash, u.Hash)) return null;
        return new OpcUaUserIdentity(userName, UaUserTokenType.UserName, Roles(u.Roles));
    }

    public OpcUaUserIdentity? ValidateCertificate(X509Certificate2 certificate)
    {
        lock (_certs)
            return _certs.TryGetValue(certificate.Thumbprint, out var c) ? new OpcUaUserIdentity(c.Name, UaUserTokenType.Certificate, Roles(c.Roles)) : null;
    }

    private static HashSet<string> Roles(string[] roles) => new(roles.Append(OpcUaRoles.AuthenticatedUser), StringComparer.Ordinal);
}

/// <summary>Credentials an <see cref="OpcUaTcpClient"/> presents in ActivateSession.</summary>
public sealed class OpcUaUserCredentials
{
    private OpcUaUserCredentials(UaUserTokenType type, string? userName, string? password, X509Certificate2? certificate)
    {
        TokenType = type;
        UserName = userName;
        Password = password;
        Certificate = certificate;
    }

    public static OpcUaUserCredentials Anonymous { get; } = new(UaUserTokenType.Anonymous, null, null, null);

    /// <summary>User name + password; the password is encrypted with the server certificate unless the token policy is None.</summary>
    public static OpcUaUserCredentials FromUserName(string userName, string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(userName);
        ArgumentNullException.ThrowIfNull(password);
        return new(UaUserTokenType.UserName, userName, password, null);
    }

    /// <summary>X.509 user certificate; it must carry its private key (used for the userTokenSignature).</summary>
    public static OpcUaUserCredentials FromCertificate(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!certificate.HasPrivateKey) throw new ArgumentException("The user certificate needs its private key.", nameof(certificate));
        return new(UaUserTokenType.Certificate, null, null, certificate);
    }

    public UaUserTokenType TokenType { get; }
    public string? UserName { get; }
    internal string? Password { get; }
    public X509Certificate2? Certificate { get; }

    public override string ToString() => TokenType switch
    {
        UaUserTokenType.UserName => $"UserName({UserName})",
        UaUserTokenType.Certificate => $"Certificate({Certificate!.Subject})",
        _ => "Anonymous",
    };
}
