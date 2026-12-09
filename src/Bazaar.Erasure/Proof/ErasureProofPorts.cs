namespace Bazaar.Erasure;

/// <summary>
/// The salt for <see cref="SubjectRefHasher"/> (doc 48 section 9). It must stay the same across erasures so the owner can check a named
/// subject against a proof, and it must never be written to the audit chain. The default reads it from settings; an Identity-owned secret
/// provider may replace it. Null means no salt is available and no proof is issued (fail closed).
/// </summary>
public interface IErasureProofSaltSource
{
    /// <summary>The salt bytes (at least <see cref="SubjectRefHasher.MinSaltLength"/>), or null when none is configured.</summary>
    ValueTask<byte[]?> GetSaltAsync(CancellationToken ct = default);
}

/// <summary>
/// Says when backups that still hold an erased person's wrapped key expire (doc 33: backup retention equals the erasure window,
/// <c>erasure.backup_window_days</c>). The proof states this date, so a run cannot issue a proof without it.
/// </summary>
public interface IBackupExpirySource
{
    /// <summary>
    /// The UTC date after which the data erased at <paramref name="erasedAt"/> is unrecoverable from backups, or null when it is not
    /// known. Null means no proof is issued; the report says so. Nothing guesses a window.
    /// </summary>
    ValueTask<DateTimeOffset?> GetBackupExpiryAsync(DateTimeOffset erasedAt, CancellationToken ct = default);
}
