using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OilGas.SCADA.OpcUa;

/// <summary>
/// Application-instance certificates and the trust list of an OPC UA application (IEC 62541-4 §6.1, -6 §6.2).
/// With a <c>rootPath</c> the store is persisted as <c>own/</c> (PFX with private key), <c>trusted/</c> and
/// <c>rejected/</c> (DER) folders; without one it lives in memory. A peer certificate is trusted when its thumbprint is in
/// the trust list or it chains to a trusted CA certificate; untrusted peers are copied to <c>rejected/</c> so an
/// administrator can move them to <c>trusted/</c>.
/// </summary>
public sealed class OpcUaCertificateStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, X509Certificate2> _trusted = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, X509Certificate2> _rejected = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="rootPath">Folder holding own/, trusted/ and rejected/ (created when missing); null for an in-memory store.</param>
    public OpcUaCertificateStore(string? rootPath = null)
    {
        RootPath = rootPath;
        if (rootPath is null) return;
        Directory.CreateDirectory(OwnPath!);
        Directory.CreateDirectory(TrustedPath!);
        Directory.CreateDirectory(RejectedPath!);
        Reload();
    }

    public string? RootPath { get; }
    public string? OwnPath => RootPath is null ? null : Path.Combine(RootPath, "own");
    public string? TrustedPath => RootPath is null ? null : Path.Combine(RootPath, "trusted");
    public string? RejectedPath => RootPath is null ? null : Path.Combine(RootPath, "rejected");

    /// <summary>Accept any untrusted (but otherwise valid) peer certificate. For tests and commissioning only.</summary>
    public bool AutoAcceptUntrusted { get; set; }

    /// <summary>Called when a certificate fails validation; return true to accept it anyway.</summary>
    public Func<X509Certificate2, StatusCode, bool>? ValidationCallback { get; set; }

    public IReadOnlyList<X509Certificate2> TrustedCertificates { get { lock (_gate) return [.. _trusted.Values]; } }
    public IReadOnlyList<X509Certificate2> RejectedCertificates { get { lock (_gate) return [.. _rejected.Values]; } }

    /// <summary>Re-read the trusted/ and rejected/ folders.</summary>
    public void Reload()
    {
        if (RootPath is null) return;
        lock (_gate)
        {
            _trusted.Clear();
            _rejected.Clear();
            foreach (var (dir, into) in new[] { (TrustedPath!, _trusted), (RejectedPath!, _rejected) })
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    if (!f.EndsWith(".der", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".cer", StringComparison.OrdinalIgnoreCase)) continue;
                    try { var c = X509CertificateLoader.LoadCertificateFromFile(f); into[c.Thumbprint] = c; }
                    catch (CryptographicException) { /* skip unreadable files */ }
                }
        }
    }

    /// <summary>Add a peer (or CA) certificate to the trust list (and remove it from the rejected list).</summary>
    public void AddTrusted(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var pub = X509CertificateLoader.LoadCertificate(certificate.RawData);
        lock (_gate)
        {
            _trusted[pub.Thumbprint] = pub;
            _rejected.Remove(pub.Thumbprint);
        }
        if (RootPath is null) return;
        File.WriteAllBytes(Path.Combine(TrustedPath!, FileName(pub, ".der")), pub.RawData);
        foreach (var f in Directory.EnumerateFiles(RejectedPath!, $"*{pub.Thumbprint}*")) File.Delete(f);
    }

    public bool RemoveTrusted(X509Certificate2 certificate)
    {
        bool removed;
        lock (_gate) removed = _trusted.Remove(certificate.Thumbprint);
        if (RootPath is not null)
            foreach (var f in Directory.EnumerateFiles(TrustedPath!, $"*{certificate.Thumbprint}*")) { File.Delete(f); removed = true; }
        return removed;
    }

    public bool IsTrusted(X509Certificate2 certificate)
    {
        lock (_gate) return _trusted.ContainsKey(certificate.Thumbprint);
    }

    private void AddRejected(X509Certificate2 certificate)
    {
        var pub = X509CertificateLoader.LoadCertificate(certificate.RawData);
        lock (_gate)
        {
            if (_rejected.ContainsKey(pub.Thumbprint)) return;
            _rejected[pub.Thumbprint] = pub;
        }
        if (RootPath is not null)
        {
            try { File.WriteAllBytes(Path.Combine(RejectedPath!, FileName(pub, ".der")), pub.RawData); }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// Validate a peer application (or user) certificate: validity period, then trust (thumbprint in the trust list or a chain
    /// to a trusted CA). Returns Good, BadCertificateTimeInvalid or BadCertificateUntrusted after applying
    /// <see cref="ValidationCallback"/> and <see cref="AutoAcceptUntrusted"/>; rejected certificates are recorded.
    /// </summary>
    public StatusCode Validate(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var status = Check(certificate);
        if (status.IsGood) return status;
        if (ValidationCallback?.Invoke(certificate, status) == true) return StatusCode.Good;
        if (AutoAcceptUntrusted && status == StatusCode.BadCertificateUntrusted) return StatusCode.Good;
        AddRejected(certificate);
        return status;
    }

    private StatusCode Check(X509Certificate2 cert)
    {
        var now = DateTime.Now;
        if (now < cert.NotBefore || now > cert.NotAfter) return StatusCode.BadCertificateTimeInvalid;
        X509Certificate2[] roots;
        lock (_gate)
        {
            if (_trusted.ContainsKey(cert.Thumbprint)) return StatusCode.Good;
            roots = [.. _trusted.Values];
        }
        if (roots.Length == 0) return StatusCode.BadCertificateUntrusted;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.CustomTrustStore.AddRange(roots);
        try
        {
            if (chain.Build(cert) && chain.ChainElements.Count > 1) return StatusCode.Good;
        }
        catch (CryptographicException) { }
        return StatusCode.BadCertificateUntrusted;
    }

    // ---------------- own certificate ----------------

    /// <summary>
    /// Return the application-instance certificate for <paramref name="applicationUri"/> from own/ (persisted store) or
    /// create a self-signed one (and save it as PFX when the store is persisted).
    /// </summary>
    public X509Certificate2 GetOrCreateApplicationCertificate(string applicationUri, string applicationName, IEnumerable<string>? hostNames = null,
        int keySize = 2048, string? pfxPassword = null)
    {
        if (RootPath is not null)
        {
            foreach (var f in Directory.EnumerateFiles(OwnPath!, "*.pfx"))
            {
                try
                {
                    var c = LoadPfx(f, pfxPassword);
                    if (c.HasPrivateKey && GetApplicationUri(c) == applicationUri && DateTime.Now < c.NotAfter) return c;
                }
                catch (CryptographicException) { }
            }
        }
        var cert = CreateApplicationInstanceCertificate(applicationUri, applicationName, hostNames, keySize);
        if (RootPath is not null) File.WriteAllBytes(Path.Combine(OwnPath!, FileName(cert, ".pfx")), cert.Export(X509ContentType.Pkcs12, pfxPassword));
        return cert;
    }

    /// <summary>
    /// Create a self-signed application-instance certificate: RSA (SHA-256), SubjectAltName with the ApplicationUri as URI plus
    /// DNS/IP host names, BasicConstraints CA=false, KeyUsage DigitalSignature|NonRepudiation|KeyEncipherment|DataEncipherment|KeyCertSign,
    /// EKU serverAuth+clientAuth, subject/authority key identifiers.
    /// </summary>
    public static X509Certificate2 CreateApplicationInstanceCertificate(string applicationUri, string applicationName, IEnumerable<string>? hostNames = null,
        int keySize = 2048, TimeSpan? lifetime = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);
        using var rsa = RSA.Create(keySize);
        var subject = new X500DistinguishedName($"CN={applicationName.Replace(",", " ")}, O=OilGas.Net");
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri(applicationUri));
        var hosts = new HashSet<string>(hostNames ?? [Environment.MachineName, "localhost"], StringComparer.OrdinalIgnoreCase);
        foreach (var h in hosts)
        {
            if (string.IsNullOrWhiteSpace(h)) continue;
            if (IPAddress.TryParse(h.Trim('[', ']'), out var ip)) san.AddIpAddress(ip);
            else { try { san.AddDnsName(h); } catch (ArgumentException) { /* not a valid DNS name */ } }
        }
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation |
            X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment | X509KeyUsageFlags.KeyCertSign, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")], false));
        var ski = new X509SubjectKeyIdentifierExtension(req.PublicKey, false);
        req.CertificateExtensions.Add(ski);
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(ski));
        var now = DateTimeOffset.UtcNow;
        using var created = req.CreateSelfSigned(now.AddDays(-1), now.Add(lifetime ?? TimeSpan.FromDays(365 * 5)));
        // Round-trip through PKCS#12 so the private key is usable (and exportable) on every platform.
        return LoadPfx(created.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>Load a certificate with private key from PKCS#12 bytes.</summary>
    public static X509Certificate2 LoadPfx(byte[] data, string? password) =>
        X509CertificateLoader.LoadPkcs12(data, password, KeyFlags);

    /// <summary>Load a certificate with private key from a .pfx/.p12 file.</summary>
    public static X509Certificate2 LoadPfx(string path, string? password = null) =>
        X509CertificateLoader.LoadPkcs12FromFile(path, password, KeyFlags);

    /// <summary>Load a public certificate from DER (or PEM) bytes.</summary>
    public static X509Certificate2 LoadDer(byte[] data) => X509CertificateLoader.LoadCertificate(data);

    /// <summary>Load a public certificate from a .der/.cer file.</summary>
    public static X509Certificate2 LoadDer(string path) => X509CertificateLoader.LoadCertificateFromFile(path);

    private static X509KeyStorageFlags KeyFlags => OperatingSystem.IsMacOS() ? X509KeyStorageFlags.Exportable : X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet;

    /// <summary>The ApplicationUri (first URI entry of the SubjectAltName extension), or null.</summary>
    public static string? GetApplicationUri(X509Certificate2 certificate)
    {
        foreach (var ext in certificate.Extensions)
        {
            if (ext.Oid?.Value != "2.5.29.17") continue;
            try
            {
                var seq = new AsnReader(ext.RawData, AsnEncodingRules.DER).ReadSequence();
                var uriTag = new Asn1Tag(TagClass.ContextSpecific, 6);
                while (seq.HasData)
                {
                    var tag = seq.PeekTag();
                    if (tag.HasSameClassAndValue(uriTag)) return seq.ReadCharacterString(UniversalTagNumber.IA5String, uriTag);
                    seq.ReadEncodedValue();
                }
            }
            catch (AsnContentException) { }
        }
        return null;
    }

    private static string FileName(X509Certificate2 c, string ext)
    {
        var cn = c.GetNameInfo(X509NameType.SimpleName, false);
        foreach (var ch in Path.GetInvalidFileNameChars()) cn = cn.Replace(ch, '_');
        return $"{cn} [{c.Thumbprint}]{ext}";
    }
}
