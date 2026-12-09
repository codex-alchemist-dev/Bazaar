using System.Security.Cryptography;

namespace Bazaar.Release.Sbom;

/// <summary>
/// Verifies a signed SBOM on install and on update (doc 49 section 3). It recomputes the SBOM digest and the signed digest itself and
/// checks them against the pinned key, so a tampered SBOM, a swapped archive or a different key is refused. Every downloaded archive
/// must be in the attestation with the same hash.
/// </summary>
public sealed class SbomVerifier(ISbomSignatureChecker checker, ISbomValidator validator) : ISbomVerifier
{
    /// <inheritdoc />
    public SbomVerification Verify(string version, ReadOnlySpan<byte> sbomJson, SbomAttestation attestation, IReadOnlyList<SbomArchive> downloadedArchives)
    {
        ArgumentNullException.ThrowIfNull(attestation);
        ArgumentNullException.ThrowIfNull(downloadedArchives);
        if (!string.Equals(attestation.Version, version, StringComparison.Ordinal))
        {
            return new SbomVerification(false, "version_mismatch");
        }

        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(sbomJson)), attestation.SbomSha256, StringComparison.Ordinal))
        {
            return new SbomVerification(false, "sbom_hash_mismatch");
        }

        if (!validator.Validate(sbomJson).Valid)
        {
            return new SbomVerification(false, "sbom_invalid");
        }

        if (downloadedArchives.Count == 0)
        {
            return new SbomVerification(false, "archive_missing");
        }

        foreach (var archive in downloadedArchives)
        {
            var attested = attestation.Archives.FirstOrDefault(a => a.Name == archive.Name);
            if (attested is null)
            {
                return new SbomVerification(false, "archive_missing");
            }

            if (!string.Equals(attested.Sha256Hex, archive.Sha256Hex, StringComparison.Ordinal))
            {
                return new SbomVerification(false, "archive_hash_mismatch");
            }
        }

        if (!string.Equals(attestation.KeyFingerprint, checker.KeyFingerprint, StringComparison.Ordinal))
        {
            return new SbomVerification(false, "wrong_key");
        }

        byte[] envelope;
        try
        {
            envelope = Convert.FromBase64String(attestation.Signature);
        }
        catch (FormatException)
        {
            return new SbomVerification(false, "bad_signature");
        }

        var digest = SbomAttestation.BoundDigest(attestation.Version, attestation.SbomSha256, attestation.Archives);
        return checker.Verify(digest, envelope) ? new SbomVerification(true, "ok") : new SbomVerification(false, "bad_signature");
    }
}

/// <summary>
/// Checks the signing envelope Identity's update-feed signer writes (doc 76 section 6.3, PROPOSED): format byte 1, algorithm byte 1
/// (ECDSA P-256 with SHA-256), a 4-byte key version, then the 64-byte IEEE P1363 signature. The public key is pinned by the client.
/// </summary>
public sealed class EcdsaP256EnvelopeChecker : ISbomSignatureChecker
{
    private readonly byte[] _spki;

    /// <summary>Pins a key given as SubjectPublicKeyInfo DER.</summary>
    public EcdsaP256EnvelopeChecker(byte[] subjectPublicKeyInfo)
    {
        ArgumentNullException.ThrowIfNull(subjectPublicKeyInfo);
        _spki = [.. subjectPublicKeyInfo];
        KeyFingerprint = Convert.ToHexStringLower(SHA256.HashData(_spki));
    }

    /// <inheritdoc />
    public string KeyFingerprint { get; }

    /// <inheritdoc />
    public bool Verify(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> envelope)
    {
        if (envelope.Length != 6 + 64 || envelope[0] != 1 || envelope[1] != 1)
        {
            return false;
        }

        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(_spki, out _);
            // Identity's engine signs the message it is given with SHA-256 (ECDSA over SHA-256 of the message), and the feed hands it a digest as
            // the message. So the signed bytes are SHA-256 of the digest, the same rule as EcdsaEnvelopeSignatureVerifier in Bazaar.Updates.
            return key.VerifyData(digest, envelope[6..], HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
