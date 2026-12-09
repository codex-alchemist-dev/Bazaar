using System.Security.Cryptography;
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
        var kekId = kek.KekId;
        var wrapped = await kek.WrapAsync(plaintext, associatedData, ct).ConfigureAwait(false);
        return KekSealedValue.Compose(kekId, wrapped);
    }

    /// <inheritdoc />
    public async ValueTask<byte[]> UnsealAsync(ReadOnlyMemory<byte> sealedValue, ReadOnlyMemory<byte> associatedData, CancellationToken ct)
    {
        if (!KekSealedValue.TryParse(sealedValue, out var keyId, out var wrappedPart))
        {
            throw new CryptographicException("Sealed value is malformed.");
        }

        try
        {
            return await kek.UnwrapAsync(keyId, wrappedPart, associatedData, ct).ConfigureAwait(false);
        }
        catch (KekUnwrapException)
        {
            throw new CryptographicException("The sealed key could not be opened.");
        }
    }
}
