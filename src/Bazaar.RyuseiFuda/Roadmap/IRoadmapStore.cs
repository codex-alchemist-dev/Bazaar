namespace Bazaar.RyuseiFuda.Roadmap;

/// <summary>The storage read by the roadmap (doc 38, Layer 3). Implemented by <c>Bazaar.RyuseiFuda.Postgres</c>.</summary>
public interface IRoadmapStore
{
    /// <summary>Loads the roadmap rows of one Vault and classifies them. Empty when the Vault has no roadmap documents.</summary>
    Task<RoadmapLoad> LoadAsync(Guid vaultId, CancellationToken ct);
}
