using System.Globalization;
using Bazaar.Server.Gc.Body;

namespace Bazaar.Server.Portability.Personal;

/// <summary>
/// <see cref="IPersonalFieldDecryptor"/> over the GC body codec. It only opens: <see cref="IGcBodyCodec.OpenAsync"/> reads the stored
/// wrapped key and never creates one, so a missing or destroyed key gives <c>null</c> (the exporter then refuses) and never a new key.
/// It cannot write: it holds no key store, only the codec's read path.
/// </summary>
public sealed class GcBodyPersonalFieldDecryptor(IGcBodyCodec codec) : IPersonalFieldDecryptor
{
    /// <inheritdoc />
    public async Task<string?> DecryptAsync(string subjectId, PersonalEnvelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (!Guid.TryParse(envelope.KeyId, CultureInfo.InvariantCulture, out var keyId))
            return null;
        return await codec.OpenAsync(envelope.Ciphertext, keyId, envelope.Nonce, ct).ConfigureAwait(false);
    }
}
