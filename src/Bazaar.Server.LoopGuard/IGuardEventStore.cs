namespace Bazaar.Server.LoopGuard;

/// <summary>
/// Writes the <c>guard_event</c> audit row of a loop-guard trip (docs/design/06 "Loop guards"). The Postgres implementation lives
/// in <c>Bazaar.Server.LoopGuard.Postgres</c>.
/// </summary>
public interface IGuardEventStore
{
    /// <summary>Appends one <c>guard_event</c> row for the GC, guard kind and counters JSON.</summary>
    Task RecordAsync(Guid gcId, string kind, string countersJson, CancellationToken cancellationToken);
}
