using System.Buffers;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace Bazaar.Server.ArchiveSync.Postgres;

/// <summary>
/// The Postgres <see cref="ISyncCursorStore"/> over <c>archive_sync_cursor</c> (doc 76 section 9.4). A cursor never moves back in time: an
/// advance with an older confirmation is ignored in the same statement. The target must already exist (the table's foreign key); a cursor for
/// an unknown target fails loudly instead of being invented.
/// </summary>
public sealed class PostgresSyncCursorStore(NpgsqlDataSource dataSource) : ISyncCursorStore
{
    private const string _get = "SELECT last_item, confirmed_at FROM archive_sync_cursor WHERE target_id = $1 AND stream = $2";
    private const string _advance =
        "INSERT INTO archive_sync_cursor (target_id, stream, last_item, confirmed_at) VALUES ($1, $2, $3, $4) " +
        "ON CONFLICT (target_id, stream) DO UPDATE SET last_item = EXCLUDED.last_item, confirmed_at = EXCLUDED.confirmed_at " +
        "WHERE archive_sync_cursor.confirmed_at <= EXCLUDED.confirmed_at";

    /// <inheritdoc />
    public async ValueTask<SyncCursor?> GetAsync(string targetId, string stream, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_get);
        cmd.Parameters.Add(Sql.P(targetId));
        cmd.Parameters.Add(Sql.P(stream));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new SyncCursor(targetId, stream, reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1))
            : null;
    }

    /// <inheritdoc />
    public async ValueTask AdvanceAsync(SyncCursor cursor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        await using var cmd = dataSource.CreateCommand(_advance);
        cmd.Parameters.Add(Sql.P(cursor.TargetId));
        cmd.Parameters.Add(Sql.P(cursor.Stream));
        cmd.Parameters.Add(Sql.P(cursor.LastItem));
        cmd.Parameters.Add(Sql.P(cursor.ConfirmedAt));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>The Postgres <see cref="IArchiveManifestStore"/> over <c>archive_sync_manifest</c> (doc 76 section 9.4): each child's last confirmed objects.</summary>
public sealed class PostgresArchiveManifestStore(NpgsqlDataSource dataSource) : IArchiveManifestStore
{
    private const string _list =
        "SELECT object_key, sha256, confirmed_at FROM archive_sync_manifest WHERE target_id = $1 ORDER BY object_key COLLATE \"C\"";
    private const string _upsert =
        "INSERT INTO archive_sync_manifest (target_id, object_key, sha256, confirmed_at) VALUES ($1, $2, $3, $4) " +
        "ON CONFLICT (target_id, object_key) DO UPDATE SET sha256 = EXCLUDED.sha256, confirmed_at = EXCLUDED.confirmed_at";
    private const string _remove = "DELETE FROM archive_sync_manifest WHERE target_id = $1 AND object_key = $2";

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ManifestEntry>> ListAsync(string targetId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_list);
        cmd.Parameters.Add(Sql.P(targetId));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<ManifestEntry>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new ManifestEntry(targetId, reader.GetString(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2)));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask UpsertAsync(ManifestEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var cmd = dataSource.CreateCommand(_upsert);
        cmd.Parameters.Add(Sql.P(entry.TargetId));
        cmd.Parameters.Add(Sql.P(entry.ObjectKey));
        cmd.Parameters.Add(Sql.P(entry.Sha256));
        cmd.Parameters.Add(Sql.P(entry.ConfirmedAt));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask RemoveAsync(string targetId, string objectKey, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_remove);
        cmd.Parameters.Add(Sql.P(targetId));
        cmd.Parameters.Add(Sql.P(objectKey));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>The Postgres <see cref="IArchiveSnapshotMap"/> over <c>archive_sync_snapshot</c> (doc 76 section 9.4): a composite snapshot id to each child's own id.</summary>
public sealed class PostgresArchiveSnapshotMap(NpgsqlDataSource dataSource) : IArchiveSnapshotMap
{
    private const string _put =
        "INSERT INTO archive_sync_snapshot (snapshot_id, per_target) VALUES ($1, $2::jsonb) " +
        "ON CONFLICT (snapshot_id) DO UPDATE SET per_target = EXCLUDED.per_target";
    private const string _list = "SELECT snapshot_id, per_target::text FROM archive_sync_snapshot";

    /// <inheritdoc />
    public async ValueTask PutAsync(string snapshotId, IReadOnlyDictionary<string, string> perTarget, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(perTarget);
        await using var cmd = dataSource.CreateCommand(_put);
        cmd.Parameters.Add(Sql.P(snapshotId));
        cmd.Parameters.Add(Sql.P(Write(perTarget)));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> ListAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_list);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var all = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            all[reader.GetString(0)] = Read(reader.GetString(1));
        }

        return all;
    }

    private static string Write(IReadOnlyDictionary<string, string> map)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (target, snapshot) in map.OrderBy(m => m.Key, StringComparer.Ordinal))
            {
                writer.WriteString(target, snapshot);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static Dictionary<string, string> Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            map[property.Name] = property.Value.GetString() ?? throw new InvalidDataException("A child snapshot id is null.");
        }

        return map;
    }
}
