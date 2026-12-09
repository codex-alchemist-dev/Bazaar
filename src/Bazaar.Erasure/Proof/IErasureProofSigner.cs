namespace Bazaar.Erasure;

/// <summary>
/// Signs and verifies erasure proofs (design doc 48, section 9, PROPOSED: asynchronous and key-version pinned). The real key is held by the
/// Identity Service, so the erasure path only sees this interface. Signing is two steps: <see cref="GetLiveKeyIdAsync"/> names the live key
/// including its version, the proof records that id in its signed bytes, and <see cref="SignAsync"/> then signs with exactly that version. A
/// rotation between the two steps makes <see cref="SignAsync"/> fail closed; nothing re-signs with another key.
/// </summary>
public interface IErasureProofSigner
{
    /// <summary>
    /// Identifier of the live signing key, version included (for example <c>erasure-proof/v3</c>). It is stored with each proof so a verifier
    /// knows which key to check. Throws <see cref="ErasureProofSignerUnavailableException"/> when no signer is composed, and
    /// <see cref="ErasureProofSigningException"/> when the key service refuses.
    /// </summary>
    ValueTask<string> GetLiveKeyIdAsync(CancellationToken ct = default);

    /// <summary>
    /// Signs the bytes of a proof (<see cref="ErasureProof.SignedBytes"/>) with exactly the key version named by <paramref name="keyId"/>.
    /// Throws <see cref="ErasureProofKeyNotLiveException"/> when that version is no longer the live, usable one, and
    /// <see cref="ErasureProofSigningException"/> for any other refusal. It never signs with a different version.
    /// </summary>
    ValueTask<byte[]> SignAsync(string keyId, ReadOnlyMemory<byte> data, CancellationToken ct = default);

    /// <summary>
    /// Returns true when <paramref name="signature"/> is a valid signature over <paramref name="data"/> under the public key of the version
    /// named by <paramref name="keyId"/>. Retired versions still verify. An unknown or malformed key id, or a service failure, returns false.
    /// </summary>
    ValueTask<bool> VerifyAsync(string keyId, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, CancellationToken ct = default);
}

/// <summary>The key service refused or failed. The exception carries no key or message bytes.</summary>
public class ErasureProofSigningException(string message) : Exception(message);

/// <summary>No signer is composed (no key service). The erasure runs without a proof and the report says so.</summary>
public sealed class ErasureProofSignerUnavailableException() : ErasureProofSigningException("No erasure proof signer is available.");

/// <summary>The pinned key version is not the live, usable version any more (it was rotated or retired). The caller may look the key up again.</summary>
public sealed class ErasureProofKeyNotLiveException(string keyId) : ErasureProofSigningException("The pinned erasure proof signing key is no longer live.")
{
    /// <summary>The key id that was pinned.</summary>
    public string KeyId { get; } = keyId;
}

/// <summary>Checks an erasure proof against a signer.</summary>
public static class ErasureProofVerifier
{
    /// <summary>
    /// Returns true when <paramref name="signature"/> is valid over the proof's canonical bytes under the key version the proof names
    /// (<see cref="ErasureProof.SigningKeyId"/>, which is part of the signed bytes). A proof whose named key id or bytes were changed fails.
    /// </summary>
    public static async ValueTask<bool> VerifyAsync(ErasureProof proof, byte[] signature, IErasureProofSigner signer, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(signer);

        return await signer.VerifyAsync(proof.SigningKeyId, proof.SignedBytes(), signature, ct).ConfigureAwait(false);
    }
}
