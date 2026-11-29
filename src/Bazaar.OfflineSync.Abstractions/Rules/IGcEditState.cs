namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>State the GC edit rule needs: write-id claims and the per-message version rows.</summary>
public interface IGcEditState
{
    /// <summary>Atomically claims a write id. Returns false when the id was already claimed.</summary>
    ValueTask<bool> TryClaimWriteAsync(Guid writeId, CancellationToken cancellationToken);

    /// <summary>
    /// Appends an edit version row and assigns its server sequence. Must check for an existing edit
    /// with the same base version in the same atomic step as the append.
    /// </summary>
    ValueTask<GcEditAppend> AppendVersionAsync(string messageId, string? baseVersion, Guid writeId, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken);

    /// <summary>The current version of a message (highest sequence), or null when it has no edits.</summary>
    ValueTask<GcEditRow?> GetCurrentAsync(string messageId, CancellationToken cancellationToken);
}
