namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>State the last-writer-wins rules need: write-id claims, the current value per key and its history.</summary>
public interface ILastWriterWinsState
{
    /// <summary>Atomically claims a write id. Returns false when the id was already claimed.</summary>
    ValueTask<bool> TryClaimWriteAsync(Guid writeId, CancellationToken cancellationToken);

    /// <summary>The current value of a key, or null when none was ever stored.</summary>
    ValueTask<LwwEntry?> GetCurrentAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    /// Stores an entry for a key. When <paramref name="becomesCurrent"/> is true the entry replaces the
    /// current value and the previous current value moves to history. Otherwise the entry goes to history.
    /// </summary>
    ValueTask SaveAsync(string key, LwwEntry entry, bool becomesCurrent, CancellationToken cancellationToken);
}
