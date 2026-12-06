using Bazaar.Contracts.Gc;

namespace Bazaar.Server.Gc.Read;

/// <summary>The GC catch-up read a consumer such as the dashboard needs. The Postgres provider implements it.</summary>
public interface IGcCatchUpProvider
{
    /// <summary>The viewer's unread GCs, messages and mentions.</summary>
    Task<IReadOnlyList<GcCatchUpItem>> GetAsync(GcPrincipal viewer, CancellationToken ct);
}
