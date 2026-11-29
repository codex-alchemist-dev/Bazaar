using Bazaar.Contracts.Soul;

namespace Bazaar.Server.Souls;

/// <summary>
/// The append-only version chain of a Soul (docs/design/07-soul-system.md). The Postgres implementation is
/// <c>SoulVersioningService</c> in <c>Bazaar.Server.Souls.Postgres</c>; consumers depend on this interface only.
/// </summary>
public interface ISoulVersioning
{
    /// <summary>Appends one version. Throws <see cref="SoulVersionConflictException"/> when the expected version is not the head.</summary>
    Task<SoulVersion> AppendAsync(SoulVersionAppend append, CancellationToken cancellationToken = default);

    /// <summary>The head version number, or 0 when the Soul has no versions yet.</summary>
    Task<int> GetHeadAsync(Guid soulId, CancellationToken cancellationToken = default);

    /// <summary>One version, or null when it does not exist.</summary>
    Task<SoulVersion?> GetAsync(Guid soulId, int version, CancellationToken cancellationToken = default);

    /// <summary>All versions of one Soul, oldest first.</summary>
    Task<IReadOnlyList<SoulVersion>> ListAsync(Guid soulId, CancellationToken cancellationToken = default);
}
