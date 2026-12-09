using System.Globalization;
using Bazaar.Erasure;
using Cdax.Identity.Signing;

namespace Bazaar.Server.Identity.Signing;

/// <summary>
/// Signs erasure proofs (doc 48 section 9, PROPOSED) with Identity's <c>erasure-proof</c> key, pinned to one key version. The key id is
/// <c>erasure-proof/v{version}</c>. <see cref="GetLiveKeyIdAsync"/> reads the live version; <see cref="SignAsync"/> signs and then checks
/// that the version that signed is the pinned one. <see cref="ISigningKeyService.SignAsync"/> has no version parameter (it always uses the
/// live key), so the pin is enforced by that check: a signature from any other version is dropped and the call fails closed with
/// <see cref="ErasureProofKeyNotLiveException"/>, never returned. A retired version cannot sign again, so a pinned version that was
/// rotated away can never produce a signature. Only ECDSA P-256 is accepted. Verification checks the named version's public key.
/// </summary>
public sealed class ErasureProofKeySigner(ISigningKeyService keys) : IErasureProofSigner
{
    /// <summary>The Identity key purpose.</summary>
    public const string Purpose = "erasure-proof";

    private const string _actor = "erasure-proof-signer";
    private const string _prefix = Purpose + "/v";

    /// <inheritdoc />
    public async ValueTask<string> GetLiveKeyIdAsync(CancellationToken ct = default)
    {
        try
        {
            await SigningBootstrap.EnsureAsync(keys, Purpose, _actor, ct).ConfigureAwait(false);
            var key = await keys.GetPublicKeyAsync(Purpose, _actor, ct).ConfigureAwait(false);
            if (!key.IsLive || key.Algorithm != SigningAlgorithm.EcdsaP256Sha256)
            {
                throw new ErasureProofSigningException("The erasure proof key is not a live ECDSA P-256 key.");
            }

            return _prefix + key.Version.ToString(CultureInfo.InvariantCulture);
        }
        catch (SigningKeyException ex)
        {
            throw new ErasureProofSigningException($"The key service refused: {ex.Reason}.");
        }
    }

    /// <inheritdoc />
    public async ValueTask<byte[]> SignAsync(string keyId, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (!TryParse(keyId, out var pinned))
        {
            throw new ErasureProofSigningException("The key id is not an erasure proof key id.");
        }

        try
        {
            var result = await keys.SignAsync(Purpose, data, _actor, ct).ConfigureAwait(false);
            if (result.Version != pinned)
            {
                throw new ErasureProofKeyNotLiveException(keyId);
            }

            return result.Algorithm == SigningAlgorithm.EcdsaP256Sha256
                ? result.Signature
                : throw new ErasureProofSigningException("The erasure proof key is not ECDSA P-256.");
        }
        catch (SigningKeyException ex)
        {
            throw new ErasureProofSigningException($"The key service refused: {ex.Reason}.");
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> VerifyAsync(string keyId, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, CancellationToken ct = default)
    {
        if (!TryParse(keyId, out var version))
        {
            return false;
        }

        try
        {
            return await keys.VerifyAsync(Purpose, data, signature, version, ct).ConfigureAwait(false);
        }
        catch (SigningKeyException)
        {
            return false;
        }
    }

    private static bool TryParse(string keyId, out int version)
    {
        version = 0;
        return keyId is not null
            && keyId.StartsWith(_prefix, StringComparison.Ordinal)
            && int.TryParse(keyId.AsSpan(_prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out version)
            && version > 0
            && string.Equals(keyId, _prefix + version.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}

/// <summary>The signer when no key service is composed. It makes the erasure run without a proof; it never signs.</summary>
internal sealed class UnavailableErasureProofSigner : IErasureProofSigner
{
    public ValueTask<string> GetLiveKeyIdAsync(CancellationToken ct = default) => throw new ErasureProofSignerUnavailableException();

    public ValueTask<byte[]> SignAsync(string keyId, ReadOnlyMemory<byte> data, CancellationToken ct = default) => throw new ErasureProofSignerUnavailableException();

    public ValueTask<bool> VerifyAsync(string keyId, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, CancellationToken ct = default) => ValueTask.FromResult(false);
}
