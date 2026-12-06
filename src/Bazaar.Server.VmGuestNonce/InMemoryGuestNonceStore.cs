using System.Security.Cryptography;

namespace Bazaar.Server.VmGuestNonce;

/// <summary>
/// An in-process <see cref="IGuestNonceStore"/>, for tests and for hosts without a database. It holds one row per VM and loses them on restart, so a
/// restarted host issues fresh nonces when its VMs start again. Every operation runs under one lock, so consuming is atomic.
/// </summary>
public sealed class InMemoryGuestNonceStore : IGuestNonceStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, GuestNonceRecord> _rows = [];

    /// <inheritdoc />
    public ValueTask UpsertAsync(GuestNonceRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        var copy = Copy(record);
        lock (_gate)
        {
            _rows[record.VmId] = copy;
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<bool> TryConsumeAsync(Guid vmId, byte[] hash, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(hash);
        lock (_gate)
        {
            if (!_rows.TryGetValue(vmId, out var row) || row.ConsumedAt is not null || now >= row.ExpiresAt)
            {
                return ValueTask.FromResult(false);
            }

            if (!CryptographicOperations.FixedTimeEquals(row.Hash, hash))
            {
                return ValueTask.FromResult(false);
            }

            _rows[vmId] = row with { ConsumedAt = now };
            return ValueTask.FromResult(true);
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> HasPendingAsync(Guid vmId, DateTimeOffset now, CancellationToken ct)
    {
        lock (_gate)
        {
            var pending = _rows.TryGetValue(vmId, out var row) && row.ConsumedAt is null && now < row.ExpiresAt;
            return ValueTask.FromResult(pending);
        }
    }

    /// <inheritdoc />
    public ValueTask DeleteAsync(Guid vmId, CancellationToken ct)
    {
        lock (_gate)
        {
            _rows.Remove(vmId);
        }

        return ValueTask.CompletedTask;
    }

    private static GuestNonceRecord Copy(GuestNonceRecord record) =>
        record with { Hash = (byte[])record.Hash.Clone() };
}
