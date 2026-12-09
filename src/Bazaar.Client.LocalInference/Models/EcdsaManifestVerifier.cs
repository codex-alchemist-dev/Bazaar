using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Client.LocalInference.Models;

/// <summary>
/// Signs and verifies model manifests with ECDSA P-256 (doc 31, Questions 6). The signature field reads
/// <c>&lt;keyId&gt;.&lt;base64url of the 64-byte IEEE P1363 signature&gt;</c>. The signed bytes are the manifest as
/// <see cref="ModelManifestReader.Serialize"/> writes it with the signature field absent (UTF-8).
/// </summary>
public static class ManifestSigning
{
    /// <summary>The bytes a signature covers.</summary>
    public static byte[] CanonicalBytes(ModelManifest manifest) =>
        Encoding.UTF8.GetBytes(ModelManifestReader.Serialize(manifest with { Signature = null }));

    /// <summary>Signs a manifest. Release tooling and tests use this; the client never holds a private key.</summary>
    public static string Sign(ModelManifest manifest, ECDsa privateKey, string keyId)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        if (!TrustedManifestKey.IsValidKeyId(keyId))
        {
            throw new ArgumentException("Key id must be 1 to 64 letters, digits, '_' or '-'.", nameof(keyId));
        }

        var signature = privateKey.SignData(CanonicalBytes(manifest), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return keyId + "." + Base64Url(signature);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static byte[]? FromBase64Url(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '=');
        try
        {
            return Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>
/// Accepts a manifest only when its signature verifies against a key in the <see cref="ManifestTrustRoot"/> that is
/// inside its validity window. An unknown key id, a malformed signature or any crypto error rejects; nothing throws.
/// With the empty shipped trust root this rejects every signature.
/// </summary>
public sealed class EcdsaManifestVerifier : IManifestVerifier
{
    private readonly ManifestTrustRoot _trustRoot;
    private readonly TimeProvider _time;

    public EcdsaManifestVerifier(ManifestTrustRoot trustRoot, TimeProvider? time = null)
    {
        _trustRoot = trustRoot ?? throw new ArgumentNullException(nameof(trustRoot));
        _time = time ?? TimeProvider.System;
    }

    public bool Verify(ModelManifest manifest, string signature)
    {
        try
        {
            var dot = signature.IndexOf('.', StringComparison.Ordinal);
            if (dot <= 0 || !_trustRoot.TryGet(signature[..dot], out var key))
            {
                return false;
            }

            var now = _time.GetUtcNow();
            if ((key.NotBefore is { } from && now < from) || (key.NotAfter is { } to && now > to))
            {
                return false;
            }

            var raw = ManifestSigning.FromBase64Url(signature[(dot + 1)..]);
            if (raw is not { Length: 64 })
            {
                return false;
            }

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key.PublicKey), out _);
            return ecdsa.VerifyData(ManifestSigning.CanonicalBytes(manifest), raw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception error) when (error is CryptographicException or FormatException or ModelFormatException or ArgumentException)
        {
            return false;
        }
    }
}
