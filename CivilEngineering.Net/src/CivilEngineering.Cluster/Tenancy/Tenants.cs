using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CivilEngineering.Cluster.Http;

namespace CivilEngineering.Cluster.Tenancy;

/// <summary>Per-tenant limits. Null or non-positive values mean "unlimited".</summary>
public sealed record TenantLimits
{
    /// <summary>Unlimited.</summary>
    public static TenantLimits Unlimited { get; } = new();

    /// <summary>Most tasks of the tenant leased at the same time (fair share of the workers).</summary>
    public int? MaxConcurrentTasks { get; init; }

    /// <summary>Most jobs of the tenant queued or running at the same time.</summary>
    public int? MaxActiveJobs { get; init; }

    /// <summary>Total number of tasks the tenant may ever submit (a simple usage quota).</summary>
    public long? TaskQuota { get; init; }
}

/// <summary>A tenant: its identifier, limits and the SHA-256 hash of its API key (the key itself is never stored).</summary>
public sealed class Tenant
{
    internal Tenant(string id, byte[]? keyHash, TenantLimits limits)
    {
        Id = id; KeyHash = keyHash; Limits = limits;
    }

    /// <summary>Tenant identifier.</summary>
    public string Id { get; }

    /// <summary>Limits.</summary>
    public TenantLimits Limits { get; }

    /// <summary>True when the tenant can authenticate with an API key.</summary>
    public bool HasApiKey => KeyHash is not null;

    internal byte[]? KeyHash { get; }
}

/// <summary>Tenant entry of a tenants JSON document (<c>CENET_CLUSTER_TENANTS</c> or a tenants file).</summary>
public sealed class TenantConfig
{
    /// <summary>Tenant identifier.</summary>
    public string Id { get; set; } = "";

    /// <summary>Plain API key (hashed on load). Prefer <see cref="ApiKeySha256"/> in shared configuration.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Hex SHA-256 of the UTF-8 API key (see <see cref="ApiKeyHasher.Hash"/>).</summary>
    public string? ApiKeySha256 { get; set; }

    /// <summary>See <see cref="TenantLimits.MaxConcurrentTasks"/>.</summary>
    public int? MaxConcurrentTasks { get; set; }

    /// <summary>See <see cref="TenantLimits.MaxActiveJobs"/>.</summary>
    public int? MaxActiveJobs { get; set; }

    /// <summary>See <see cref="TenantLimits.TaskQuota"/>.</summary>
    public long? TaskQuota { get; set; }
}

/// <summary>API key hashing and constant-time comparison.</summary>
public static class ApiKeyHasher
{
    /// <summary>Lower-case hex SHA-256 of the UTF-8 key; store this instead of the key.</summary>
    public static string Hash(string apiKey) => Convert.ToHexStringLower(HashBytes(apiKey));

    internal static byte[] HashBytes(string apiKey)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        return SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
    }

    /// <summary>Compares two secrets in time independent of where they differ.</summary>
    public static bool FixedTimeEquals(string? a, string? b)
    {
        if (a is null || b is null) return false;
        // Hashing first makes the comparison length-independent as well.
        return CryptographicOperations.FixedTimeEquals(HashBytes(a), HashBytes(b));
    }
}

/// <summary>Thread-safe set of tenants with API-key authentication.</summary>
public sealed class TenantRegistry
{
    private readonly object _gate = new();
    private readonly List<Tenant> _tenants = [];

    /// <summary>Registered tenants in registration order.</summary>
    public IReadOnlyList<Tenant> All
    {
        get { lock (_gate) return [.. _tenants]; }
    }

    /// <summary>Adds a tenant. <paramref name="apiKey"/> is hashed immediately; null means in-process use only.</summary>
    /// <exception cref="ArgumentException">Duplicate identifier.</exception>
    public Tenant Add(string id, string? apiKey, TenantLimits? limits = null) =>
        Add(id, apiKey is null ? null : ApiKeyHasher.HashBytes(apiKey), limits);

    /// <summary>Adds a tenant from the hex SHA-256 of its key.</summary>
    public Tenant AddHashed(string id, string apiKeySha256, TenantLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(apiKeySha256);
        byte[] hash;
        try { hash = Convert.FromHexString(apiKeySha256); }
        catch (FormatException ex) { throw new ArgumentException($"Tenant '{id}': apiKeySha256 is not hex.", nameof(apiKeySha256), ex); }
        if (hash.Length != 32) throw new ArgumentException($"Tenant '{id}': apiKeySha256 must be 64 hex characters.", nameof(apiKeySha256));
        return Add(id, hash, limits);
    }

    private Tenant Add(string id, byte[]? hash, TenantLimits? limits)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("A tenant needs an id.", nameof(id));
        var t = new Tenant(id, hash, limits ?? TenantLimits.Unlimited);
        lock (_gate)
        {
            if (_tenants.Any(x => x.Id == id)) throw new ArgumentException($"Tenant '{id}' already exists.", nameof(id));
            _tenants.Add(t);
        }
        return t;
    }

    /// <summary>Tenant by identifier, or null.</summary>
    public Tenant? Find(string id)
    {
        lock (_gate) return _tenants.FirstOrDefault(t => t.Id == id);
    }

    /// <summary>
    /// Tenant owning <paramref name="apiKey"/>, or null. Every tenant's hash is compared in constant time, so the
    /// response time does not reveal which tenant or how many bytes matched.
    /// </summary>
    public Tenant? Authenticate(string? apiKey)
    {
        if (string.IsNullOrEmpty(apiKey)) return null;
        var hash = ApiKeyHasher.HashBytes(apiKey);
        Tenant? found = null;
        foreach (var t in All)
            if (t.KeyHash is { } h && CryptographicOperations.FixedTimeEquals(h, hash) && found is null) found = t;
        return found;
    }

    /// <summary>Adds tenants from configuration entries.</summary>
    public TenantRegistry AddRange(IEnumerable<TenantConfig> configs)
    {
        ArgumentNullException.ThrowIfNull(configs);
        foreach (var c in configs)
        {
            var limits = new TenantLimits { MaxConcurrentTasks = c.MaxConcurrentTasks, MaxActiveJobs = c.MaxActiveJobs, TaskQuota = c.TaskQuota };
            if (!string.IsNullOrEmpty(c.ApiKeySha256)) AddHashed(c.Id, c.ApiKeySha256, limits);
            else if (!string.IsNullOrEmpty(c.ApiKey)) Add(c.Id, c.ApiKey, limits);
            else throw new ArgumentException($"Tenant '{c.Id}' needs apiKey or apiKeySha256.");
        }
        return this;
    }

    /// <summary>
    /// Parses a tenants JSON array, e.g.
    /// <c>[{"id":"acme","apiKeySha256":"…","maxConcurrentTasks":4,"maxActiveJobs":10,"taskQuota":100000}]</c>.
    /// </summary>
    /// <exception cref="FormatException">Invalid JSON.</exception>
    public static TenantRegistry FromJson(string json)
    {
        List<TenantConfig>? list;
        try { list = JsonSerializer.Deserialize(json, ClusterJsonContext.Default.ListTenantConfig); }
        catch (JsonException ex) { throw new FormatException($"Invalid tenants JSON: {ex.Message}", ex); }
        return new TenantRegistry().AddRange(list ?? []);
    }
}
