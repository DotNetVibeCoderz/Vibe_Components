using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OilGas.TwinServer.Security;

/// <summary>PBKDF2-SHA256 password hashing (<c>PBKDF2-SHA256$iterations$salt$hash</c>, base64).</summary>
public static class PasswordHashing
{
    private const string Prefix = "PBKDF2-SHA256";
    public const int DefaultIterations = 210_000;

    public static string Hash(string password, int iterations = DefaultIterations)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        return $"{Prefix}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string? encoded)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(encoded)) return false;
        var parts = encoded.Split('$');
        if (parts.Length != 4 || parts[0] != Prefix || !int.TryParse(parts[1], out int iterations) || iterations < 1) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }
}

/// <summary>A stored user (the password is only kept as a PBKDF2 hash).</summary>
public sealed class TwinUser
{
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter<TwinRole>))]
    public TwinRole Role { get; set; }
    public string PasswordHash { get; set; } = "";
    public bool Disabled { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
}

/// <summary>Public view of a user (no hash).</summary>
public sealed record UserInfo(string UserName, string DisplayName, TwinRole Role, bool Disabled, DateTime CreatedAt, DateTime? LastLoginAt)
{
    public static UserInfo From(TwinUser u) => new(u.UserName, u.DisplayName, u.Role, u.Disabled, u.CreatedAt, u.LastLoginAt);
}

/// <summary>Result of a sign-in attempt.</summary>
public enum SignInResult : byte { Success, InvalidCredentials, Disabled, LockedOut }

/// <summary>
/// JSON-file user store with PBKDF2 hashed passwords and a temporary lockout after repeated failures. Thread-safe.
/// When the file does not exist and seeding is enabled, the documented demo users are created
/// (<see cref="DemoUsers"/>): change or remove them before exposing the hub beyond a lab network.
/// </summary>
public sealed class UserStore
{
    /// <summary>Documented demo users (user, password, role).</summary>
    public static readonly IReadOnlyList<(string User, string Password, TwinRole Role)> DemoUsers =
    [
        ("viewer", "Viewer#2026", TwinRole.Viewer),
        ("operator", "Operator#2026", TwinRole.Operator),
        ("engineer", "Engineer#2026", TwinRole.Engineer),
        ("admin", "Admin#2026", TwinRole.Admin),
    ];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly object _fileGate = new();
    private readonly string _dummyHash;
    private readonly Dictionary<string, TwinUser> _users = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Failures, DateTime Until)> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _path;
    private readonly int _maxFailures;
    private readonly TimeSpan _lockout;

    /// <summary>Create a store backed by <paramref name="path"/> (null = in memory).</summary>
    public UserStore(string? path, bool seedDemoUsers = true, int maxFailedLogins = 5, TimeSpan? lockout = null, int? hashIterations = null)
    {
        _path = path;
        _maxFailures = Math.Max(1, maxFailedLogins);
        _lockout = lockout ?? TimeSpan.FromMinutes(5);
        HashIterations = hashIterations ?? PasswordHashing.DefaultIterations;
        _dummyHash = PasswordHashing.Hash(Guid.NewGuid().ToString("N"), HashIterations);
        if (path is not null && File.Exists(path))
        {
            var list = JsonSerializer.Deserialize<List<TwinUser>>(File.ReadAllText(path), Json) ?? [];
            foreach (var u in list) _users[u.UserName] = u;
        }
        if (_users.Count == 0 && seedDemoUsers)
        {
            foreach (var (user, pw, role) in DemoUsers)
                _users[user] = new TwinUser
                {
                    UserName = user, DisplayName = char.ToUpperInvariant(user[0]) + user[1..], Role = role,
                    PasswordHash = PasswordHashing.Hash(pw, HashIterations), CreatedAt = DateTime.UtcNow,
                };
            Save();
        }
    }

    /// <summary>PBKDF2 iteration count for new hashes.</summary>
    public int HashIterations { get; }

    public IReadOnlyList<UserInfo> All { get { lock (_gate) return [.. _users.Values.OrderBy(u => u.Role).ThenBy(u => u.UserName).Select(UserInfo.From)]; } }

    public UserInfo? Find(string userName) { lock (_gate) return _users.TryGetValue(userName, out var u) ? UserInfo.From(u) : null; }

    /// <summary>Verify credentials.</summary>
    public SignInResult SignIn(string userName, string password, out UserInfo? user)
    {
        user = null;
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password)) return SignInResult.InvalidCredentials;
        TwinUser? u;
        lock (_gate)
        {
            if (_failures.TryGetValue(userName, out var f) && f.Failures >= _maxFailures && f.Until > DateTime.UtcNow) return SignInResult.LockedOut;
            _users.TryGetValue(userName, out u);
        }
        // hash even for unknown users so timing does not reveal which names exist
        bool ok = PasswordHashing.Verify(password, u?.PasswordHash ?? _dummyHash);
        lock (_gate)
        {
            if (!ok || u is null)
            {
                var f = _failures.TryGetValue(userName, out var x) ? x : (0, DateTime.MinValue);
                _failures[userName] = (f.Item1 + 1, DateTime.UtcNow + _lockout);
                return SignInResult.InvalidCredentials;
            }
            _failures.Remove(userName);
            if (u.Disabled) return SignInResult.Disabled;
            u.LastLoginAt = DateTime.UtcNow;
            user = UserInfo.From(u);
        }
        Save();
        return SignInResult.Success;
    }

    /// <summary>Create a user.</summary>
    public UserInfo Create(string userName, string password, TwinRole role, string? displayName = null)
    {
        ValidateName(userName);
        ValidatePassword(password);
        var u = new TwinUser
        {
            UserName = userName.Trim(), DisplayName = string.IsNullOrWhiteSpace(displayName) ? userName.Trim() : displayName.Trim(),
            Role = role, PasswordHash = PasswordHashing.Hash(password, HashIterations), CreatedAt = DateTime.UtcNow,
        };
        lock (_gate)
        {
            if (_users.ContainsKey(u.UserName)) throw new InvalidOperationException($"User '{u.UserName}' already exists.");
            _users[u.UserName] = u;
        }
        Save();
        return UserInfo.From(u);
    }

    /// <summary>Update role, password, display name or disabled flag.</summary>
    public UserInfo Update(string userName, TwinRole? role = null, string? password = null, bool? disabled = null, string? displayName = null)
    {
        if (password is not null) ValidatePassword(password);
        UserInfo info;
        lock (_gate)
        {
            if (!_users.TryGetValue(userName, out var u)) throw new KeyNotFoundException($"User '{userName}' not found.");
            if (u.Role == TwinRole.Admin && (role is { } r && r != TwinRole.Admin || disabled == true) && CountActiveAdmins() <= 1)
                throw new InvalidOperationException("The last active Admin cannot be demoted or disabled.");
            if (role is { } nr) u.Role = nr;
            if (password is not null) u.PasswordHash = PasswordHashing.Hash(password, HashIterations);
            if (disabled is { } d) u.Disabled = d;
            if (!string.IsNullOrWhiteSpace(displayName)) u.DisplayName = displayName.Trim();
            info = UserInfo.From(u);
        }
        Save();
        return info;
    }

    /// <summary>Delete a user (the last active Admin cannot be deleted).</summary>
    public bool Delete(string userName)
    {
        lock (_gate)
        {
            if (!_users.TryGetValue(userName, out var u)) return false;
            if (u.Role == TwinRole.Admin && !u.Disabled && CountActiveAdmins() <= 1) throw new InvalidOperationException("The last active Admin cannot be deleted.");
            _users.Remove(userName);
        }
        Save();
        return true;
    }

    private int CountActiveAdmins() => _users.Values.Count(x => x.Role == TwinRole.Admin && !x.Disabled);

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 64 || !name.Trim().All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '@'))
            throw new ArgumentException("User names are 1-64 characters: letters, digits, '.', '-', '_' or '@'.");
    }

    private static void ValidatePassword(string pw)
    {
        if (string.IsNullOrEmpty(pw) || pw.Length < 8) throw new ArgumentException("Passwords need at least 8 characters.");
    }

    private void Save()
    {
        if (_path is null) return;
        lock (_fileGate)
        {
            string json;
            lock (_gate) json = JsonSerializer.Serialize(_users.Values.OrderBy(u => u.UserName).ToList(), Json);
            var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
            if (dir is not null) Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
    }
}
