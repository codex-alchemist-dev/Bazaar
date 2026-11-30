using Npgsql;

namespace Bazaar.Server.Settings.Postgres;

/// <summary>Reads the stored install-scope rows of the <c>setting</c> table (read-only).</summary>
public sealed class NpgsqlInstallSettingValues(NpgsqlDataSource dataSource) : IInstallSettingValues
{
    private const string _sql = "SELECT key, value::text FROM setting WHERE scope = 'install' AND scope_id = ''";

    public async Task<IReadOnlyDictionary<string, string>> ReadAllAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = _sql;
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            values[reader.GetString(0)] = reader.GetString(1);
        }

        return values;
    }
}
