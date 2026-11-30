namespace Bazaar.Server.VmGuestNonce;

/// <summary>One stored nonce: the hash only. There is no column for the plaintext.</summary>
/// <param name="VmId">The VM the nonce was issued for. One row per VM.</param>
/// <param name="Hash">SHA-256 of the nonce bytes.</param>
/// <param name="IssuedAt">When it was issued.</param>
/// <param name="ExpiresAt">When it stops being accepted.</param>
/// <param name="ConsumedAt">When a guest used it, or null while unused.</param>
public sealed record GuestNonceRecord(Guid VmId, byte[] Hash, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, DateTimeOffset? ConsumedAt);

/// <summary>Persistence port of the ledger. The Postgres provider implements it; an in-memory one serves tests and hosts without a database.</summary>
public interface IGuestNonceStore
{
    /// <summary>Stores the record for its VM, replacing any earlier row.</summary>
    ValueTask UpsertAsync(GuestNonceRecord record, CancellationToken ct);

    /// <summary>
    /// Marks the VM's nonce used when its hash equals <paramref name="hash"/>, it is unused and <paramref name="now"/> is before its expiry. One
    /// atomic step, so two guests presenting the same nonce cannot both win. False for every other case, and nothing changes.
    /// </summary>
    ValueTask<bool> TryConsumeAsync(Guid vmId, byte[] hash, DateTimeOffset now, CancellationToken ct);

    /// <summary>True when the VM has an unused row that has not expired at <paramref name="now"/>.</summary>
    ValueTask<bool> HasPendingAsync(Guid vmId, DateTimeOffset now, CancellationToken ct);

    /// <summary>Deletes the VM's row. A missing row is not an error.</summary>
    ValueTask DeleteAsync(Guid vmId, CancellationToken ct);
}
