using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OilGas.SCADA.OpcUa;

/// <summary>SecurityPolicy URIs supported by <see cref="OpcUaTcpClient"/> and <see cref="OpcUaTcpServer"/> (IEC 62541-7).</summary>
public static class UaSecurityPolicies
{
    public const string None = UaIds.SecurityPolicyNone;
    /// <summary>RSA-PKCS#1 v1.5 SHA-256 signatures, RSA-OAEP (SHA-1) encryption, HMAC-SHA256 + AES-256-CBC, P_SHA256.</summary>
    public const string Basic256Sha256 = "http://opcfoundation.org/UA/SecurityPolicy#Basic256Sha256";
    /// <summary>RSA-PKCS#1 v1.5 SHA-256 signatures, RSA-OAEP (SHA-1) encryption, HMAC-SHA256 + AES-128-CBC, P_SHA256.</summary>
    public const string Aes128Sha256RsaOaep = "http://opcfoundation.org/UA/SecurityPolicy#Aes128_Sha256_RsaOaep";
    /// <summary>RSA-PSS SHA-256 signatures, RSA-OAEP-SHA256 encryption, HMAC-SHA256 + AES-256-CBC, P_SHA256.</summary>
    public const string Aes256Sha256RsaPss = "http://opcfoundation.org/UA/SecurityPolicy#Aes256_Sha256_RsaPss";

    /// <summary>All supported policies, weakest first.</summary>
    public static IReadOnlyList<string> Supported { get; } = [None, Aes128Sha256RsaOaep, Basic256Sha256, Aes256Sha256RsaPss];

    public static bool IsSupported(string? uri) => uri is not null && UaSecurityPolicy.Find(uri) is not null;
}

/// <summary>One (SecurityPolicy, MessageSecurityMode) pair offered by a server endpoint or requested by a client.</summary>
public readonly record struct OpcUaEndpointSecurity(string SecurityPolicyUri, UaMessageSecurityMode SecurityMode)
{
    public static OpcUaEndpointSecurity None { get; } = new(UaSecurityPolicies.None, UaMessageSecurityMode.None);
    public static OpcUaEndpointSecurity Basic256Sha256Sign { get; } = new(UaSecurityPolicies.Basic256Sha256, UaMessageSecurityMode.Sign);
    public static OpcUaEndpointSecurity Basic256Sha256SignAndEncrypt { get; } = new(UaSecurityPolicies.Basic256Sha256, UaMessageSecurityMode.SignAndEncrypt);
    public static OpcUaEndpointSecurity Aes128Sha256RsaOaepSignAndEncrypt { get; } = new(UaSecurityPolicies.Aes128Sha256RsaOaep, UaMessageSecurityMode.SignAndEncrypt);
    public static OpcUaEndpointSecurity Aes256Sha256RsaPssSignAndEncrypt { get; } = new(UaSecurityPolicies.Aes256Sha256RsaPss, UaMessageSecurityMode.SignAndEncrypt);

    public bool IsNone => SecurityMode == UaMessageSecurityMode.None;
    public override string ToString() => $"{SecurityPolicyUri[(SecurityPolicyUri.LastIndexOf('#') + 1)..]}/{SecurityMode}";
}

/// <summary>Symmetric key set derived for one direction of a secure channel.</summary>
public sealed record OpcUaDerivedKeys(byte[] SigningKey, byte[] EncryptingKey, byte[] InitializationVector);

/// <summary>Cryptographic primitives of UA Secure Conversation (IEC 62541-6 §6.7.5) exposed for tests and tooling.</summary>
public static class OpcUaSecurity
{
    /// <summary>
    /// P_SHA256(secret, seed) from RFC 5246 §5: A(0) = seed, A(i) = HMAC(secret, A(i-1)),
    /// output = HMAC(secret, A(1) + seed) || HMAC(secret, A(2) + seed) || ... truncated to <paramref name="length"/>.
    /// </summary>
    public static byte[] PSha256(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> seed, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        var output = new byte[length];
        Span<byte> a = stackalloc byte[32];
        HMACSHA256.HashData(secret, seed, a);                 // A(1)
        var buf = new byte[32 + seed.Length];
        Span<byte> block = stackalloc byte[32];
        int pos = 0;
        while (pos < length)
        {
            a.CopyTo(buf);
            seed.CopyTo(buf.AsSpan(32));
            HMACSHA256.HashData(secret, buf, block);
            int n = Math.Min(32, length - pos);
            block[..n].CopyTo(output.AsSpan(pos));
            pos += n;
            HMACSHA256.HashData(secret, a, a);                // A(i+1)
        }
        return output;
    }

    /// <summary>
    /// Derive the symmetric keys of one channel direction: keys securing messages sent by the client use
    /// secret = ServerNonce, seed = ClientNonce; keys securing messages sent by the server use secret = ClientNonce, seed = ServerNonce.
    /// </summary>
    public static OpcUaDerivedKeys DeriveKeys(string securityPolicyUri, ReadOnlySpan<byte> secret, ReadOnlySpan<byte> seed)
    {
        var p = UaSecurityPolicy.Find(securityPolicyUri) ?? throw new ArgumentException("Unsupported security policy " + securityPolicyUri, nameof(securityPolicyUri));
        if (p.IsNone) throw new ArgumentException("SecurityPolicy None has no keys.", nameof(securityPolicyUri));
        var all = PSha256(secret, seed, p.SymSigningKeyLength + p.SymEncryptingKeyLength + p.SymBlockSize);
        return new OpcUaDerivedKeys(all[..p.SymSigningKeyLength], all[p.SymSigningKeyLength..(p.SymSigningKeyLength + p.SymEncryptingKeyLength)],
            all[(p.SymSigningKeyLength + p.SymEncryptingKeyLength)..]);
    }
}

/// <summary>Algorithm suite of one SecurityPolicy.</summary>
internal sealed class UaSecurityPolicy
{
    public const string RsaSha256Uri = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";
    public const string RsaPssSha256Uri = "http://opcfoundation.org/UA/security/rsa-pss-sha2-256";
    public const string RsaOaepUri = "http://www.w3.org/2001/04/xmlenc#rsa-oaep";
    public const string RsaOaepSha256Uri = "http://opcfoundation.org/UA/security/rsa-oaep-sha2-256";

    public required string Uri { get; init; }
    public bool IsNone { get; init; }
    public int SymSigningKeyLength { get; init; } = 32;
    public int SymEncryptingKeyLength { get; init; } = 32;
    public int SymBlockSize { get; init; } = 16;
    public int SymSignatureLength { get; init; } = 32;
    public int NonceLength { get; init; } = 32;
    public int MinAsymmetricKeyBits { get; init; } = 2048;
    public int MaxAsymmetricKeyBits { get; init; } = 4096;
    public RSAEncryptionPadding AsymEncryptionPadding { get; init; } = RSAEncryptionPadding.OaepSHA1;
    /// <summary>Bytes lost per RSA block to OAEP: 2·hLen + 2.</summary>
    public int OaepOverhead { get; init; } = 42;
    public RSASignaturePadding AsymSignaturePadding { get; init; } = RSASignaturePadding.Pkcs1;
    public string AsymSignatureUri { get; init; } = RsaSha256Uri;
    public string AsymEncryptionUri { get; init; } = RsaOaepUri;
    /// <summary>Ranking used for the endpoint SecurityLevel.</summary>
    public byte Strength { get; init; }

    public static readonly UaSecurityPolicy None = new() { Uri = UaSecurityPolicies.None, IsNone = true, NonceLength = 0 };
    public static readonly UaSecurityPolicy Basic256Sha256 = new() { Uri = UaSecurityPolicies.Basic256Sha256, Strength = 2 };
    public static readonly UaSecurityPolicy Aes128Sha256RsaOaep = new() { Uri = UaSecurityPolicies.Aes128Sha256RsaOaep, SymEncryptingKeyLength = 16, Strength = 1 };
    public static readonly UaSecurityPolicy Aes256Sha256RsaPss = new()
    {
        Uri = UaSecurityPolicies.Aes256Sha256RsaPss, AsymEncryptionPadding = RSAEncryptionPadding.OaepSHA256, OaepOverhead = 66,
        AsymSignaturePadding = RSASignaturePadding.Pss, AsymSignatureUri = RsaPssSha256Uri, AsymEncryptionUri = RsaOaepSha256Uri, Strength = 3,
    };

    public static UaSecurityPolicy? Find(string? uri) => uri switch
    {
        null or "" or UaSecurityPolicies.None => None,
        UaSecurityPolicies.Basic256Sha256 => Basic256Sha256,
        UaSecurityPolicies.Aes128Sha256RsaOaep => Aes128Sha256RsaOaep,
        UaSecurityPolicies.Aes256Sha256RsaPss => Aes256Sha256RsaPss,
        _ => null,
    };

    // ---------------- asymmetric primitives ----------------

    public byte[] Sign(RSA key, ReadOnlySpan<byte> data) => key.SignData(data, HashAlgorithmName.SHA256, AsymSignaturePadding);

    public bool Verify(RSA key, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        try { return key.VerifyData(data, signature, HashAlgorithmName.SHA256, AsymSignaturePadding); }
        catch (CryptographicException) { return false; }
    }

    public int PlainTextBlockSize(RSA receiverKey) => receiverKey.KeySize / 8 - OaepOverhead;

    /// <summary>RSA-OAEP encrypt <paramref name="plain"/> block by block (the last block may be shorter).</summary>
    public byte[] Encrypt(RSA receiverKey, ReadOnlySpan<byte> plain)
    {
        int pb = PlainTextBlockSize(receiverKey), cb = receiverKey.KeySize / 8;
        int blocks = Math.Max(1, (plain.Length + pb - 1) / pb);
        var output = new byte[blocks * cb];
        for (int i = 0; i < blocks; i++)
        {
            var src = plain.Slice(i * pb, Math.Min(pb, plain.Length - i * pb));
            if (!receiverKey.TryEncrypt(src, output.AsSpan(i * cb, cb), AsymEncryptionPadding, out int written) || written != cb)
                throw new CryptographicException("RSA encryption failed.");
        }
        return output;
    }

    /// <summary>RSA-OAEP decrypt block by block; throws <see cref="OpcUaServiceException"/> (BadSecurityChecksFailed) on any failure.</summary>
    public byte[] Decrypt(RSA ownKey, ReadOnlySpan<byte> cipher)
    {
        int cb = ownKey.KeySize / 8;
        if (cipher.Length == 0 || cipher.Length % cb != 0) throw new OpcUaServiceException(StatusCode.BadSecurityChecksFailed, "Encrypted data is not a multiple of the RSA block size");
        var output = new byte[cipher.Length];
        int pos = 0;
        try
        {
            for (int off = 0; off < cipher.Length; off += cb)
            {
                if (!ownKey.TryDecrypt(cipher.Slice(off, cb), output.AsSpan(pos), AsymEncryptionPadding, out int n))
                    throw new CryptographicException("RSA decryption failed.");
                pos += n;
            }
        }
        catch (CryptographicException) { throw new OpcUaServiceException(StatusCode.BadSecurityChecksFailed, "Asymmetric decryption failed"); }
        return output[..pos];
    }

    public static byte[] Concat(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var r = new byte[a.Length + b.Length];
        a.CopyTo(r);
        b.CopyTo(r.AsSpan(a.Length));
        return r;
    }

    /// <summary>Check that the RSA key length of a certificate fits the policy.</summary>
    public bool KeySizeAllowed(X509Certificate2 cert)
    {
        using var rsa = cert.GetRSAPublicKey();
        return rsa is not null && rsa.KeySize >= MinAsymmetricKeyBits && rsa.KeySize <= MaxAsymmetricKeyBits;
    }
}

/// <summary>Keys of one SecurityToken of a secure channel (both directions).</summary>
internal sealed class UaSecurityToken : IDisposable
{
    public UaSecurityToken(UaSecurityPolicy policy, uint tokenId, uint lifetimeMs, byte[] clientNonce, byte[] serverNonce, bool isClient)
    {
        TokenId = tokenId;
        ExpiresAt = DateTime.UtcNow.AddMilliseconds(lifetimeMs * 1.25);
        var clientKeys = OpcUaSecurity.DeriveKeys(policy.Uri, serverNonce, clientNonce);
        var serverKeys = OpcUaSecurity.DeriveKeys(policy.Uri, clientNonce, serverNonce);
        Send = isClient ? clientKeys : serverKeys;
        Receive = isClient ? serverKeys : clientKeys;
        SendAes = Aes.Create(); SendAes.Key = Send.EncryptingKey;
        ReceiveAes = Aes.Create(); ReceiveAes.Key = Receive.EncryptingKey;
    }

    public uint TokenId { get; }
    public DateTime ExpiresAt { get; }
    public OpcUaDerivedKeys Send { get; }
    public OpcUaDerivedKeys Receive { get; }
    public Aes SendAes { get; }
    public Aes ReceiveAes { get; }

    public void Dispose() { SendAes.Dispose(); ReceiveAes.Dispose(); }
}
