using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.DataVolume;

/// <summary>
/// The re-wrap store the KEK generation jobs discover for the data volume (doc 63 section 6, "KEK rotation re-wraps the descriptor"; doc 14 "Retired generation
/// cleanup and the re-wrap pass"). The descriptor holds two wraps (the volume key and the marker key) under one KEK id, so it is one row, <see cref="RowKey"/>: the
/// row's wrap is the volume key wrap, and replacing it also moves the marker key wrap in the same descriptor, so the descriptor is never half moved.
/// The replacement is crash safe: the new descriptor is written beside the old one and flushed, then read back and checked (both keys must open under the target KEK
/// and the volume key must be the one the old descriptor held), and only then renamed over the old one. Until that rename the old descriptor is the file on disk and
/// still opens the volume; a leftover temp file is not a descriptor. The volume key is never held by the host (the volume unit holds it), so the store works on
/// wrapped bytes and the marker key only, and zeroes every key it opened. A second concurrent re-wrap of the same descriptor throws <see cref="KekRewrapBusyException"/>.
/// </summary>
public sealed class DescriptorRewrapStore(DataVolumeOptions options, IKekProvider kek, Func<IAuditLog?>? audit = null, TimeProvider? time = null) : IKekGenerationKeyedRewrapStore
{
    /// <summary>The row key of the one descriptor.</summary>
    public const string RowKey = "volume-descriptor";

    /// <summary>The audit kind of a descriptor re-wrap.</summary>
    public const string AuditKind = "data_volume.descriptor.rewrapped";

    private int _running;

    /// <inheritdoc />
    public async Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct)
    {
        if (afterKey is not null && string.CompareOrdinal(RowKey, afterKey) <= 0)
            return [];

        var descriptor = await DescriptorStore.ReadAsync(options.DescriptorPath, ct);
        if (descriptor is null)
            return [];

        var installId = descriptor.InstallId;
        var volumeId = descriptor.VolumeId;
        return [new KekKeyedWrapRecord(RowKey, descriptor.KekId, descriptor.WrappedVolumeKey, id => VolumeKeyCustody.VolumeKeyAssociatedData(installId, volumeId, id))];
    }

    /// <inheritdoc />
    public async Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
    {
        if (!string.Equals(key, RowKey, StringComparison.Ordinal))
            return false;

        if (!string.Equals(kekId, kek.KekId, StringComparison.Ordinal))
            throw new ArgumentException("The descriptor is re-wrapped only under the active KEK.", nameof(kekId));

        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            throw new KekRewrapBusyException("The volume descriptor is being re-wrapped by another run; it is left for the next run.");

        try
        {
            var current = await DescriptorStore.ReadAsync(options.DescriptorPath, ct);
            if (current is null || !CryptographicOperations.FixedTimeEquals(current.WrappedVolumeKey, expected.Span))
                return false;

            byte[]? oldVolumeKey = null;
            byte[]? marker = null;
            try
            {
                // The retained generation's wraps open by id through the provider; the new volume wrap was already checked by the re-wrap, and is checked again below.
                marker = await kek.UnwrapAsync(current.KekId, current.WrappedMarkerKey, VolumeKeyCustody.MarkerKeyAssociatedData(current.InstallId, current.VolumeId, current.KekId), ct);
                oldVolumeKey = await kek.UnwrapAsync(current.KekId, current.WrappedVolumeKey, VolumeKeyCustody.VolumeKeyAssociatedData(current.InstallId, current.VolumeId, current.KekId), ct);
                var newMarker = await VolumeKeyCustody.WrapMarkerKeyAsync(kek, current.InstallId, current.VolumeId, marker, ct);
                var next = current with { KekId = kekId, WrappedVolumeKey = replacement.ToArray(), WrappedMarkerKey = newMarker };
                var volumeKey = oldVolumeKey;
                var markerKey = marker;
                await DescriptorStore.ReplaceAsync(options.DescriptorPath, next, (written, token) => VerifyAsync(written, volumeKey, markerKey, token), ct);
            }
            finally
            {
                if (marker is not null)
                    CryptographicOperations.ZeroMemory(marker);

                if (oldVolumeKey is not null)
                    CryptographicOperations.ZeroMemory(oldVolumeKey);
            }

            await AuditAsync(current.KekId, kekId, ct);
            return true;
        }
        catch (KekUnwrapException)
        {
            // The descriptor opens under no generation this provider holds: left alone (the old file stays), reported by the caller as not moved.
            return false;
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async ValueTask VerifyAsync(DataVolumeDescriptor written, byte[] volumeKey, byte[] markerKey, CancellationToken ct)
    {
        var volume = await VolumeKeyCustody.UnwrapVolumeKeyAsync(kek, written, ct);
        var marker = await VolumeKeyCustody.UnwrapMarkerKeyAsync(kek, written, ct);
        try
        {
            if (!string.Equals(written.KekId, kek.KekId, StringComparison.Ordinal)
                || !CryptographicOperations.FixedTimeEquals(volume, volumeKey)
                || !CryptographicOperations.FixedTimeEquals(marker, markerKey))
            {
                throw new InvalidDataException("The rewritten volume descriptor does not hold the same keys; the old descriptor is kept.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(volume);
            CryptographicOperations.ZeroMemory(marker);
        }
    }

    private async Task AuditAsync(string from, string to, CancellationToken ct)
    {
        if (audit?.Invoke() is not { } log)
            return;

        var node = new JsonObject { ["from"] = from, ["to"] = to };
        await log.AppendAsync(new AuditEntry((time ?? TimeProvider.System).GetUtcNow(), "host", AuditKind, node.ToJsonString()), ct);
    }
}
