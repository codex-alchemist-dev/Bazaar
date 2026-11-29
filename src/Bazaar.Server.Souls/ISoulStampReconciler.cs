using Bazaar.Souls.Abstractions;

namespace Bazaar.Server.Souls;

/// <summary>
/// Finds Soul stamps in the GC log that no longer name a real Soul version. There is no foreign key between GC and Souls
/// (owner, 2026-11-16), so this check is what notices a dangling stamp after a restore or an erase. It is read-only and bounded;
/// it never repairs. The Postgres implementation is <c>SoulStampReconciler</c> in <c>Bazaar.Server.Souls.Postgres</c>.
/// </summary>
public interface ISoulStampReconciler
{
    /// <summary>The most dangling stamps one run reports.</summary>
    const int DefaultLimit = 100;

    /// <summary>The dangling stamps, sorted, up to <paramref name="limit"/>. Empty means every stamp resolves.</summary>
    Task<IReadOnlyList<SoulRef>> FindDanglingAsync(int limit, CancellationToken cancellationToken);
}
