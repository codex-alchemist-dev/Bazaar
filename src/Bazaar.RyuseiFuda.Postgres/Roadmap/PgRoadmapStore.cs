using Bazaar.RyuseiFuda.Roadmap;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>The Postgres <see cref="IRoadmapStore"/>: reads the roadmap rows through <see cref="RoadmapRepository"/>.</summary>
public sealed class PgRoadmapStore(NpgsqlDataSource dataSource) : IRoadmapStore
{
    /// <inheritdoc />
    public Task<RoadmapLoad> LoadAsync(Guid vaultId, CancellationToken ct) => RoadmapRepository.LoadAsync(dataSource, vaultId, ct);
}
