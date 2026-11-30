using Bazaar.Server.Blobs;
using Cdax.Settings;

namespace Bazaar.Server.Gc;

/// <summary>Reads <c>gc.blob_max_bytes</c> for the blob upload route, so the setting is the one place the limit is set.</summary>
public sealed class GcBlobSizeLimit(ISettingStore settings) : IBlobSizeLimit
{
    /// <inheritdoc />
    public async ValueTask<long?> GetMaxBytesAsync(CancellationToken ct) =>
        await settings.GetAsync(GcSettings.BlobMaxBytesKey, cancellationToken: ct).ConfigureAwait(false);
}
