using Cdax.Settings;

namespace Bazaar.Server.Gc;

/// <summary>Reads <c>gc.message_max_bytes</c> for writers outside the GC module (the agent post sink).</summary>
public sealed class GcMessageLimit(ISettingStore? settings = null) : IGcMessageLimit
{
    /// <inheritdoc />
    public async ValueTask<int> MaxBytesAsync(CancellationToken ct) =>
        Math.Min(GcLimits.MaxMessageBytes, await GcSettings.MessageMaxBytesAsync(settings, ct).ConfigureAwait(false));
}
