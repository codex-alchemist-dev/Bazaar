using Bazaar.Degradation;

namespace Bazaar.Server.TimeMachine;

/// <summary>
/// <see cref="IForkLinkStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). Looking up or appending a link
/// throws <see cref="PartUnavailableException"/>, so a fork is refused before any fork is provisioned; listing answers empty.
/// </summary>
public sealed class UnavailableForkLinkStore(DegradedPart part) : IForkLinkStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<ForkLink?> FindAsync(Guid sourceGcId, long sourceSeq, Guid requestId, CancellationToken ct) =>
        Task.FromException<ForkLink?>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<(ForkLink Link, bool Created)> AppendAsync(ForkLink link, CancellationToken ct) =>
        Task.FromException<(ForkLink Link, bool Created)>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<ForkLink>> ListBySourceAsync(Guid sourceGcId, CancellationToken ct) => Task.FromResult<IReadOnlyList<ForkLink>>([]);
}
