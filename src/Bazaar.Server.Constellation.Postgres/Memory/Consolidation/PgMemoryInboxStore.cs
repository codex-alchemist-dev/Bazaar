using Bazaar.Server.Constellation.MemoryInbox;
using System.Text;
using System.Text.Json;
using Bazaar.Server.ColumnSeal;
using Npgsql;

namespace Bazaar.Server.Constellation.Memory;

/// <summary>The durable <see cref="IMemoryInboxStore"/> over <c>constellation_memory_inbox_item</c> (docs/design/08-memory-system.md section 7.4).</summary>
public sealed class PgMemoryInboxStore(NpgsqlDataSource dataSource, IColumnSealer sealer) : IMemoryInboxStore
{
    private static ColumnSealContext ContextFor(Guid id) => new("constellation_memory_inbox_item", "payload", id.ToString("D"), "memory-inbox");

    private const int _maxPage = 200;
    private const string _columns = "id, agent_id, op, kind, target_path, base_version, payload_ct, payload_nonce, payload_key_id, derived_from, tainted, run_id, status, decided_by, decided_at, decision, created_at";

    /// <inheritdoc />
    public async Task AddAsync(IReadOnlyList<InboxItem> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var item in items)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(new InboxPayload(item.NoteText, item.Title, item.Reason), InboxPayloadJson.Default.InboxPayload);
            var sealedValue = await sealer.SealAsync(json, ContextFor(item.Id), ct).ConfigureAwait(false);
            await using var cmd = dataSource.CreateCommand("""
                INSERT INTO constellation_memory_inbox_item
                    (id, agent_id, op, kind, target_path, base_version, payload_ct, payload_nonce, payload_key_id, derived_from, tainted, run_id, status, created_at)
                VALUES (@id, @agent, @op, @kind, @path, @base, @ct, @nonce, @key, @derived, @tainted, @run, 'pending', @at)
                ON CONFLICT (id) DO NOTHING
                """);
            cmd.Parameters.AddWithValue("id", item.Id);
            cmd.Parameters.AddWithValue("agent", item.AgentId);
            cmd.Parameters.AddWithValue("op", OpText(item.Op));
            cmd.Parameters.AddWithValue("kind", item.Kind == InboxKind.Patch ? "patch" : "failure_lesson");
            cmd.Parameters.AddWithValue("path", item.TargetPath);
            cmd.Parameters.AddWithValue("base", (object?)item.BaseVersion ?? DBNull.Value);
            cmd.Parameters.AddWithValue("ct", sealedValue.Ciphertext.ToArray());
            cmd.Parameters.AddWithValue("nonce", sealedValue.Nonce.ToArray());
            cmd.Parameters.AddWithValue("key", sealedValue.KeyId);
            cmd.Parameters.AddWithValue("derived", item.DerivedFrom.ToArray());
            cmd.Parameters.AddWithValue("tainted", item.Tainted);
            cmd.Parameters.AddWithValue("run", item.RunId);
            cmd.Parameters.AddWithValue("at", item.CreatedAt);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<InboxItem?> GetAsync(Guid id, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM constellation_memory_inbox_item WHERE id = @id");
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? await ReadAsync(reader, ct).ConfigureAwait(false) : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<InboxItem>> ListAsync(string? agentId, InboxStatus? status, int limit, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand($"""
            SELECT {_columns} FROM constellation_memory_inbox_item
             WHERE (@agent::text IS NULL OR agent_id = @agent) AND (@status::text IS NULL OR status = @status)
             ORDER BY created_at DESC, id LIMIT @limit
            """);
        cmd.Parameters.AddWithValue("agent", (object?)agentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("status", status is { } s ? StatusText(s) : DBNull.Value);
        cmd.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, _maxPage));
        var list = new List<InboxItem>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(await ReadAsync(reader, ct).ConfigureAwait(false));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<int> CountPendingAsync(string agentId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT count(*) FROM constellation_memory_inbox_item WHERE agent_id = @agent AND status = 'pending'");
        cmd.Parameters.AddWithValue("agent", agentId);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public async Task<DateTimeOffset?> NewestAsync(string agentId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT max(created_at) FROM constellation_memory_inbox_item WHERE agent_id = @agent");
        cmd.Parameters.AddWithValue("agent", agentId);
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is DateTime at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : null;
    }

    /// <inheritdoc />
    public async Task<bool> TryDecideAsync(Guid id, InboxStatus status, string decidedBy, string? note, DateTimeOffset at, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("""
            UPDATE constellation_memory_inbox_item
               SET status = @status, decided_by = @by, decided_at = @at, decision = @note
             WHERE id = @id AND status = 'pending'
            """);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("status", StatusText(status));
        cmd.Parameters.AddWithValue("by", decidedBy);
        cmd.Parameters.AddWithValue("at", at);
        cmd.Parameters.AddWithValue("note", (object?)note ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<int> ExpireAsync(DateTimeOffset olderThan, DateTimeOffset at, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("""
            UPDATE constellation_memory_inbox_item
               SET status = 'stale', decided_by = 'system', decided_at = @at, decision = 'expired'
             WHERE status = 'pending' AND created_at < @older
            """);
        cmd.Parameters.AddWithValue("older", olderThan);
        cmd.Parameters.AddWithValue("at", at);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> DeleteForAgentAsync(string agentId, IReadOnlyCollection<string>? paths, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("""
            DELETE FROM constellation_memory_inbox_item
             WHERE agent_id = @agent AND (@paths::text[] IS NULL OR target_path = ANY(@paths))
            """);
        cmd.Parameters.AddWithValue("agent", agentId);
        cmd.Parameters.Add(new NpgsqlParameter("paths", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text) { Value = paths is null ? DBNull.Value : paths.ToArray() });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string OpText(InboxOp op) => op switch { InboxOp.Create => "create", InboxOp.Rewrite => "rewrite", _ => "deprecate" };

    private static string StatusText(InboxStatus s) => s switch { InboxStatus.Pending => "pending", InboxStatus.Promoted => "promoted", InboxStatus.Rejected => "rejected", _ => "stale" };

    private async Task<InboxItem> ReadAsync(NpgsqlDataReader r, CancellationToken ct)
    {
        var id = r.GetGuid(0);
        var opened = await sealer.OpenAsync(new SealedColumnValue(r.GetFieldValue<byte[]>(6), r.GetFieldValue<byte[]>(7), r.GetGuid(8)), ContextFor(id), ct).ConfigureAwait(false);
        var payload = JsonSerializer.Deserialize(Encoding.UTF8.GetString(opened), InboxPayloadJson.Default.InboxPayload)!;
        return new InboxItem(
            id,
            r.GetString(1),
            r.GetString(2) switch { "create" => InboxOp.Create, "rewrite" => InboxOp.Rewrite, _ => InboxOp.Deprecate },
            r.GetString(3) == "patch" ? InboxKind.Patch : InboxKind.FailureLesson,
            r.GetString(4),
            r.IsDBNull(5) ? null : r.GetInt64(5),
            payload.Text,
            payload.Title,
            r.GetFieldValue<string[]>(9),
            r.GetBoolean(10),
            payload.Reason,
            r.GetString(11),
            r.GetString(12) switch { "promoted" => InboxStatus.Promoted, "rejected" => InboxStatus.Rejected, "stale" => InboxStatus.Stale, _ => InboxStatus.Pending },
            r.IsDBNull(13) ? null : r.GetString(13),
            r.IsDBNull(14) ? null : r.GetFieldValue<DateTimeOffset>(14),
            r.IsDBNull(15) ? null : r.GetString(15),
            r.GetFieldValue<DateTimeOffset>(16));
    }
}

internal sealed record InboxPayload(string Text, string Title, string Reason);

[System.Text.Json.Serialization.JsonSerializable(typeof(InboxPayload))]
internal sealed partial class InboxPayloadJson : System.Text.Json.Serialization.JsonSerializerContext;
