using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Identity.Kek;
using Cdax.Identity.Signing;

namespace Bazaar.Server.Identity.Signing;

/// <summary>
/// Seals signing-key private bytes under the host KEK (<see cref="IKekProvider"/>, doc 14 "One KEK for the secret store"). The sealed value
/// is a 2-byte big-endian KEK id length, the KEK id (UTF-8), then the provider's wrapped bytes, so a key sealed under an older KEK still
/// opens after the KEK rotates, as long as the provider still holds that id.
/// </summary>
public sealed class KekKeySealer(IKekProvider kek) : IKeySealer
{
    /// <inheritdoc />
    public async ValueTask<byte[]> SealAsync(ReadOnlyMemory<byte> plaintext, ReadOnlyMemory<byte> associatedData, CancellationToken ct)
    {
        var id = Encoding.UTF8.GetBytes(kek.KekId);
        if (id.Length is 0 or > ushort.MaxValue)
        {
            throw new CryptographicException("The KEK id is empty or too long.");
        }

        var wrapped = await kek.WrapAsync(plaintext, associatedData, ct).ConfigureAwait(false);
        var output = new byte[2 + id.Length + wrapped.Length];
        BinaryPrimitives.WriteUInt16BigEndian(output, (ushort)id.Length);
        id.CopyTo(output, 2);
        wrapped.CopyTo(output, 2 + id.Length);
        return output;
    }

    /// <inheritdoc />
    public async ValueTask<byte[]> UnsealAsync(ReadOnlyMemory<byte> sealedValue, ReadOnlyMemory<byte> associatedData, CancellationToken ct)
    {
        var span = sealedValue.Span;
        if (span.Length < 3)
        {
            throw new CryptographicException("Sealed value is too short.");
        }

        var idLength = BinaryPrimitives.ReadUInt16BigEndian(span);
        if (idLength == 0 || span.Length < 2 + idLength)
        {
            throw new CryptographicException("Sealed value is malformed.");
        }

        var keyId = Encoding.UTF8.GetString(span.Slice(2, idLength));
        try
        {
            return await kek.UnwrapAsync(keyId, sealedValue[(2 + idLength)..], associatedData, ct).ConfigureAwait(false);
        }
        catch (KekUnwrapException)
        {
            throw new CryptographicException("The sealed key could not be opened.");
        }
    }
}
