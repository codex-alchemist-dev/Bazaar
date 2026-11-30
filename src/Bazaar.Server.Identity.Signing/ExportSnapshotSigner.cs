using System.Buffers.Binary;
using Bazaar.Server.ExportFramework;
using Cdax.Identity.Signing;

namespace Bazaar.Server.Identity.Signing;

/// <summary>
/// Doc 76 section 6.3 round-trip token signer over Identity's <c>export</c> key. The signature is an envelope (doc 76, PROPOSED): format
/// byte <c>0x01</c>, algorithm byte (1 ECDSA P-256, 2 Ed25519), key version as 4 bytes big-endian, then the signature. Verification reads
/// the algorithm and version from the envelope; a bad or unknown envelope verifies as false.
/// </summary>
public sealed class ExportSnapshotSigner(ISigningKeyService keys) : ISnapshotSigner
{
    /// <summary>The key purpose.</summary>
    public const string Purpose = "export";

    /// <summary>Error code when the key service refuses.</summary>
    public const string KeyRefused = "signing_key_refused";

    private const string _actor = "export-snapshot-signer";
    private const int _headerLength = 6;

    /// <inheritdoc />
    public async ValueTask<SignatureResult> SignAsync(ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        try
        {
            await SigningBootstrap.EnsureAsync(keys, Purpose, _actor, ct).ConfigureAwait(false);
            var r = await keys.SignAsync(Purpose, payload, _actor, ct).ConfigureAwait(false);
            var envelope = new byte[_headerLength + r.Signature.Length];
            envelope[0] = 1;
            envelope[1] = (byte)r.Algorithm;
            BinaryPrimitives.WriteInt32BigEndian(envelope.AsSpan(2), r.Version);
            r.Signature.CopyTo(envelope, _headerLength);
            return SignatureResult.Success(envelope);
        }
        catch (SigningKeyException)
        {
            return SignatureResult.Failed(KeyRefused);
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> VerifyAsync(ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> signature, CancellationToken ct)
    {
        if (signature.Length <= _headerLength)
        {
            return false;
        }

        var header = signature.Span[.._headerLength];
        var format = header[0];
        var algorithm = header[1];
        var version = BinaryPrimitives.ReadInt32BigEndian(header.Slice(2, 4));
        if (format != 1 || !Enum.IsDefined((SigningAlgorithm)algorithm))
        {
            return false;
        }

        if (version < 1)
        {
            return false;
        }

        try
        {
            var all = await keys.ListAsync(Purpose, _actor, ct).ConfigureAwait(false);
            var key = all.FirstOrDefault(k => k.Version == version);
            return key is not null
                && (byte)key.Algorithm == algorithm
                && await keys.VerifyAsync(Purpose, payload, signature[_headerLength..], version, ct).ConfigureAwait(false);
        }
        catch (SigningKeyException)
        {
            return false;
        }
    }
}
