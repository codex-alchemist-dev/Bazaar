using Bazaar.Server.Setup.Probes;
using Npgsql;

namespace Bazaar.Server.Setup.Probes.Postgres;

/// <summary><see cref="IPostgresServerReader"/> over the one shared data source. Two read-only queries.</summary>
public sealed class NpgsqlPostgresServerReader(NpgsqlDataSource dataSource) : IPostgresServerReader
{
    /// <inheritdoc />
    public async Task<PostgresServerReading> ReadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var version = new NpgsqlCommand("SELECT current_setting('server_version_num')::int", connection);
        var versionNum = (int)(await version.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        await using var vector = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'vector')", connection);
        var pgvector = (bool)(await vector.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        return new PostgresServerReading(versionNum, pgvector);
    }
}
