using Bazaar.Server.Identity.Kek;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.ColumnSeal.Postgres;

/// <summary>
/// The KEK re-wrap store over <c>column_dek</c> (doc 14 "Retired generation cleanup and the re-wrap pass"; doc 63 section 9). A wrap's associated
/// data binds its scope and dek id (<see cref="ColumnSealNames.BuildDekAad"/>), so it is built from each row. Retired rows are included: old sealed
/// values still open under them. Replacement is one conditional UPDATE of <c>wrapped_dek</c> and <c>kek_id</c> that commits only while the stored wrap
/// is still the one that was read. The unwrapped DEK does not change, so keys cached by <see cref="ColumnDekStoreBase"/> stay valid; a cache miss
/// reads the new row and opens it under its new <c>kek_id</c>.
/// </summary>
public sealed class PostgresColumnDekRewrapStore(NpgsqlDataSource dataSource) : IKekRewrapStore
{
    private const string _listSql = """
        SELECT dek_id, scope, wrapped_dek FROM column_dek
        WHERE ($1::uuid IS NULL OR dek_id > $1)
        ORDER BY dek_id
        LIMIT $2
        """;

    private const string _replaceSql = "UPDATE column_dek SET wrapped_dek = $3, kek_id = $4 WHERE dek_id = $1 AND wrapped_dek = $2";

    /// <inheritdoc />
    public async Task<IReadOnlyList<KekWrapRecord>> ListLiveWrapsAsync(Guid? afterId, int limit, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(_listSql);
        command.Parameters.Add(new NpgsqlParameter<Guid?> { TypedValue = afterId, NpgsqlDbType = NpgsqlDbType.Uuid });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });

        var rows = new List<KekWrapRecord>(limit);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var id = reader.GetGuid(0);
            rows.Add(new KekWrapRecord(id, reader.GetFieldValue<byte[]>(2), ColumnSealNames.BuildDekAad(reader.GetString(1), id)));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<bool> ReplaceWrapAsync(Guid id, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kekId);
        await using var command = dataSource.CreateCommand(_replaceSql);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id, NpgsqlDbType = NpgsqlDbType.Uuid });
        command.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = expected.ToArray(), NpgsqlDbType = NpgsqlDbType.Bytea });
        command.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = replacement.ToArray(), NpgsqlDbType = NpgsqlDbType.Bytea });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kekId, NpgsqlDbType = NpgsqlDbType.Text });

        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }
}
