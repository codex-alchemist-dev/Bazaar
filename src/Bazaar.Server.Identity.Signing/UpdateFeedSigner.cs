using System.Buffers.Binary;
using Bazaar.UpdateFeed;
using Cdax.Identity.Signing;

namespace Bazaar.Server.Identity.Signing;

/// <summary>
/// Signs client update archives with Identity's <c>client-update</c> key (doc 37 section 4e). The signature is the same envelope as the
/// export token (doc 76 section 6.3, PROPOSED): format byte, algorithm byte, key version as 4 bytes big-endian, then the signature.
/// The key is created on first use as ECDSA P-256.
/// </summary>
public sealed class UpdateFeedSigner(ISigningKeyService keys) : IUpdateFeedSigner
{
    /// <summary>The key purpose.</summary>
    public const string Purpose = "client-update";

    private const string _actor = "update-feed-signer";

    /// <inheritdoc />
    public async Task<UpdateFeedSignature> SignAsync(ReadOnlyMemory<byte> digest, CancellationToken ct = default)
    {
        try
        {
            await SigningBootstrap.EnsureAsync(keys, Purpose, _actor, ct).ConfigureAwait(false);
            var result = await keys.SignAsync(Purpose, digest, _actor, ct).ConfigureAwait(false);
            var info = await keys.GetPublicKeyAsync(Purpose, _actor, ct).ConfigureAwait(false);
            var envelope = new byte[6 + result.Signature.Length];
            envelope[0] = 1;
            envelope[1] = (byte)result.Algorithm;
            BinaryPrimitives.WriteInt32BigEndian(envelope.AsSpan(2), result.Version);
            result.Signature.CopyTo(envelope, 6);
            return new UpdateFeedSignature(envelope, info.Fingerprint);
        }
        catch (SigningKeyException ex)
        {
            throw new UpdateFeedSigningException("the signing key service refused: " + ex.Reason);
        }
    }
}
