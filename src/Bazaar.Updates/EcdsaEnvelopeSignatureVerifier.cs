using System.Security.Cryptography;
using Cdax.Ouroboros;

namespace Bazaar.Updates;

/// <summary>
/// Verifies update packages signed by the company update key held in Identity's signing service (doc 37 section 4e, PROPOSED):
/// ECDSA P-256 with SHA-256, IEEE P1363 signature, inside the doc 76 section 6.3 envelope (format byte 1, algorithm byte 1, key version as
/// 4 bytes big-endian, then the signature). The signed message is the SHA-256 digest of the package bytes. The key is pinned as a
/// SubjectPublicKeyInfo; only that key verifies, whatever key version the envelope names. Anything malformed is false, never an exception.
/// </summary>
public sealed class EcdsaEnvelopeSignatureVerifier : IUpdateSignatureVerifier
{
    private const int _headerLength = 6;
    private const int _signatureLength = 64;
    private readonly ECDsa _key = ECDsa.Create();

    /// <summary>Pins a public key.</summary>
    /// <exception cref="ArgumentException">The bytes are not a P-256 SubjectPublicKeyInfo.</exception>
    public EcdsaEnvelopeSignatureVerifier(ReadOnlySpan<byte> subjectPublicKeyInfo)
    {
        try
        {
            _key.ImportSubjectPublicKeyInfo(subjectPublicKeyInfo, out _);
        }
        catch (CryptographicException e)
        {
            _key.Dispose();
            throw new ArgumentException("The pinned key is not a SubjectPublicKeyInfo.", nameof(subjectPublicKeyInfo), e);
        }

        if (_key.KeySize != 256)
        {
            _key.Dispose();
            throw new ArgumentException("The pinned key must be a P-256 key.", nameof(subjectPublicKeyInfo));
        }

        Fingerprint = Convert.ToHexStringLower(SHA256.HashData(subjectPublicKeyInfo));
    }

    /// <summary>Lowercase hex SHA-256 of the pinned key, the value the feed manifest carries as <c>signingKeyFingerprint</c>.</summary>
    public string Fingerprint { get; }

    /// <inheritdoc />
    public bool Verify(ReadOnlySpan<byte> package, ReadOnlySpan<byte> signature)
    {
        if (signature.Length != _headerLength + _signatureLength || signature[0] != 1 || signature[1] != 1)
        {
            return false;
        }

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(package, digest);
        try
        {
            return _key.VerifyData(digest, signature[_headerLength..], HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
