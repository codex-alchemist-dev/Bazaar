namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>State the Kanban field rule needs: write-id claims and versioned field storage.</summary>
public interface IKanbanFieldState
{
    /// <summary>Atomically claims a write id. Returns false when the id was already claimed.</summary>
    ValueTask<bool> TryClaimWriteAsync(Guid writeId, CancellationToken cancellationToken);

    /// <summary>Reads a field. A never-set field reads as a null value at version 0.</summary>
    ValueTask<KanbanFieldSnapshot> GetFieldAsync(string taskId, string field, CancellationToken cancellationToken);

    /// <summary>
    /// Compare-and-set: stores <paramref name="value"/> at version <paramref name="expectedVersion"/> + 1
    /// only when the stored version still equals <paramref name="expectedVersion"/>.
    /// </summary>
    ValueTask<bool> TryReplaceFieldAsync(string taskId, string field, long expectedVersion, string value, CancellationToken cancellationToken);
}
