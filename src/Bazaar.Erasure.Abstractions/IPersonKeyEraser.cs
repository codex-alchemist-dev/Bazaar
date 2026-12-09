using System.Data.Common;

namespace Bazaar.Erasure.Abstractions;

/// <summary>
/// Destroys the GC per-person keys of one person (migration 0008, <c>person_key</c>). Destroying a key makes every sealed
/// body that key covers unreadable; the tombstone versions are appended by the erasure flow, not here.
/// </summary>
public interface IPersonKeyEraser
{
    /// <summary>Destroys every key the person still holds and reports how many were destroyed now or were already gone.</summary>
    Task<PersonKeyEraseResult> EraseAsync(Guid personId, CancellationToken ct = default);

    /// <summary>
    /// Destroys the keys like <see cref="EraseAsync(Guid, CancellationToken)"/> and, when this run destroyed at least one key, calls
    /// <paramref name="hook"/> inside the same database transaction before it commits, so a record of the destruction (the erasure
    /// proof) commits or rolls back with it. An exception from the hook rolls the destruction back. The default implementation does
    /// not call the hook: a provider that cannot offer a shared transaction leaves the hook uncalled, and the caller reports that.
    /// </summary>
    Task<PersonKeyEraseResult> EraseAsync(Guid personId, IPersonKeyEraseCommitHook? hook, CancellationToken ct = default) =>
        EraseAsync(personId, ct);
}

/// <summary>Runs inside the key eraser's transaction, after the keys are destroyed and before the commit.</summary>
public interface IPersonKeyEraseCommitHook
{
    /// <summary>Called once per run that destroyed at least one key. <paramref name="result"/> lists the keys destroyed by this run.</summary>
    Task OnKeysDestroyedAsync(PersonKeyEraseResult result, DbConnection connection, DbTransaction transaction, CancellationToken ct);
}

/// <summary>One key destroyed by a run: its id and the scope it covered. Never key material.</summary>
public sealed record DestroyedPersonKey(Guid KeyId, string Scope);

/// <summary>
/// Counts from one run. Both zero means no key row exists for the person.
/// </summary>
public sealed record PersonKeyEraseResult(int Destroyed, int AlreadyDestroyed)
{
    /// <summary>Scope recorded for a GC per-person key (<c>person_key</c>).</summary>
    public const string GcPersonKeyScope = "gc.person-key";

    /// <summary>The keys destroyed by this run (not the ones already gone). Empty when the provider does not report them.</summary>
    public IReadOnlyList<DestroyedPersonKey> DestroyedKeys { get; init; } = [];

    /// <summary>Equality is over the two counts only; <see cref="DestroyedKeys"/> is detail and does not take part.</summary>
    public bool Equals(PersonKeyEraseResult? other) => other is not null && Destroyed == other.Destroyed && AlreadyDestroyed == other.AlreadyDestroyed;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Destroyed, AlreadyDestroyed);
}
