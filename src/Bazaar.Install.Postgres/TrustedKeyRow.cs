using System.Security.Cryptography;
using Bazaar.Install.Trust;

namespace Bazaar.Install.Postgres;

/// <summary>
/// The pure part of the trust store: turns one <c>module_trusted_key</c> row into a <see cref="TrustedModuleKey"/>, and holds the
/// P-256 rule the in-memory store also applies. Kept free of the database so the rules run without PostgreSQL.
/// </summary>
internal static class TrustedKeyRow
{
    /// <summary>
    /// Builds the key from a row's columns. Returns null for anything that must not verify: a key that is not NIST P-256, a
    /// SubjectPublicKeyInfo that does not parse or has trailing bytes, or a validity window that is empty or inverted.
    /// </summary>
    public static TrustedModuleKey? TryToKey(
        string keyId,
        string publisherId,
        byte[] publicKeySpki,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        bool revoked,
        IReadOnlyList<string> moduleIdScopes)
    {
        ArgumentNullException.ThrowIfNull(publicKeySpki);
        ArgumentNullException.ThrowIfNull(moduleIdScopes);
        if (notAfter <= notBefore)
        {
            return null;
        }

        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(publicKeySpki, out var bytesRead);
            if (bytesRead != publicKeySpki.Length || !IsNistP256(key))
            {
                key.Dispose();
                return null;
            }

            return new TrustedModuleKey(keyId, publisherId, key, notBefore, notAfter, revoked) { ModuleIdScopes = moduleIdScopes };
        }
        catch (CryptographicException)
        {
            key.Dispose();
            return null;
        }
    }

    /// <summary>True when the key is on the NIST P-256 curve. The same rule <see cref="InMemoryTrustedKeyStore"/> applies.</summary>
    public static bool IsNistP256(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var curve = key.ExportParameters(includePrivateParameters: false).Curve;
        return curve.Oid?.Value == ECCurve.NamedCurves.nistP256.Oid.Value;
    }
}
