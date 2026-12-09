using System.Globalization;
using System.Text.Json;
using Bazaar.Server.Gateway.Usage;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Gateway.Catalogue.Postgres;

/// <summary>
/// The dated price table in Postgres (doc 23, <c>price_table</c>). Rows are append-only: <see cref="SaveAsync"/> inserts the entries
/// that are new for a version and never edits or deletes one. The latest version (by first save time) is the one loaded.
/// </summary>
public sealed class PostgresPriceTableStore(NpgsqlDataSource dataSource) : IPriceTableStore
{
    /// <inheritdoc />
    public async ValueTask<PriceTable?> LoadAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT version, provider_id, model_id, valid_from, usd_per_mtok::text, source_url, confirmed_on FROM price_table " +
            "WHERE version = (SELECT version FROM price_table ORDER BY created_at DESC, version DESC LIMIT 1) " +
            "ORDER BY provider_id, model_id, valid_from");
        var entries = new List<PriceEntry>();
        string? version = null;
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            version ??= reader.GetString(0);
            using var rates = JsonDocument.Parse(reader.GetString(4));
            var root = rates.RootElement;
            entries.Add(new PriceEntry(
                reader.GetString(1),
                reader.GetString(2),
                DateOnly.FromDateTime(reader.GetDateTime(3)),
                root.GetProperty("input").GetDecimal(),
                root.GetProperty("output").GetDecimal(),
                Optional(root, "cache_read"),
                Optional(root, "cache_write_5m"),
                Optional(root, "cache_write_1h"),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : DateOnly.FromDateTime(reader.GetDateTime(6))));
        }

        return version is null ? null : new PriceTable(version, entries);
    }

    /// <inheritdoc />
    public async ValueTask SaveAsync(PriceTable table, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(table);
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        foreach (var entry in table.Entries)
        {
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO price_table (version, provider_id, model_id, valid_from, usd_per_mtok, source_url, confirmed_on) VALUES ($1, $2, $3, $4, $5::jsonb, $6, $7) ON CONFLICT DO NOTHING",
                connection,
                tx);
            cmd.Parameters.AddWithValue(table.Version);
            cmd.Parameters.AddWithValue(entry.ProviderId);
            cmd.Parameters.AddWithValue(entry.ModelId);
            cmd.Parameters.Add(new NpgsqlParameter { Value = entry.EffectiveFrom.ToDateTime(TimeOnly.MinValue), NpgsqlDbType = NpgsqlDbType.Date });
            cmd.Parameters.AddWithValue(Rates(entry));
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)entry.SourceUrl ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new NpgsqlParameter
            {
                Value = entry.ConfirmedOn is { } confirmed ? confirmed.ToDateTime(TimeOnly.MinValue) : DBNull.Value,
                NpgsqlDbType = NpgsqlDbType.Date,
            });
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static decimal? Optional(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : null;

    private static string Rates(PriceEntry e)
    {
        var parts = new List<string>
        {
            $"\"input\":{e.InputPerMillion.ToString(CultureInfo.InvariantCulture)}",
            $"\"output\":{e.OutputPerMillion.ToString(CultureInfo.InvariantCulture)}",
        };
        if (e.CacheReadPerMillion is { } read)
        {
            parts.Add($"\"cache_read\":{read.ToString(CultureInfo.InvariantCulture)}");
        }

        if (e.CacheWrite5mPerMillion is { } w5)
        {
            parts.Add($"\"cache_write_5m\":{w5.ToString(CultureInfo.InvariantCulture)}");
        }

        if (e.CacheWrite1hPerMillion is { } w1)
        {
            parts.Add($"\"cache_write_1h\":{w1.ToString(CultureInfo.InvariantCulture)}");
        }

        return "{" + string.Join(',', parts) + "}";
    }
}
