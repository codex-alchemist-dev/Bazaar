using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Constellation.Memory.Write;
using Npgsql;

namespace Bazaar.Server.Constellation.Memory;

/// <summary>
/// The durable <see cref="IMemorySpool"/> (docs/design/08-memory-system.md section 3), over <c>constellation_memory_spool</c>. An append of a
/// write id that is already stored changes nothing, so a retry is safe. Reads return writes in insertion order.
/// </summary>
public sealed class PgMemorySpool(NpgsqlDataSource dataSource, IColumnSealer sealer) : IMemorySpool
{
    /// <summary>The seal context of a spooled write's content: bound to the table, column and the write id.</summary>
    private static ColumnSealContext ContextFor(Guid writeId) =>
        new("constellation_memory_spool", "content", writeId.ToString("D"), "memory-spool");

    /// <inheritdoc />
    public async Task AppendAsync(MemoryWriteItem item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        var sealedContent = await sealer.SealAsync(Encoding.UTF8.GetBytes(item.Content), ContextFor(item.WriteId), ct).ConfigureAwait(false);
        await using var cmd = dataSource.CreateCommand("""
            INSERT INTO constellation_memory_spool (write_id, path, content_ct, content_nonce, content_key_id, gc_id, task_id, validation_summary, agent_id)
            VALUES (@id, @path, @ct, @nonce, @key_id, @gc, @task, @summary, @agent)
            ON CONFLICT (write_id) DO NOTHING
            """);
        cmd.Parameters.AddWithValue("id", item.WriteId);
        cmd.Parameters.AddWithValue("path", item.Path);
        cmd.Parameters.AddWithValue("ct", sealedContent.Ciphertext.ToArray());
        cmd.Parameters.AddWithValue("nonce", sealedContent.Nonce.ToArray());
        cmd.Parameters.AddWithValue("key_id", sealedContent.KeyId);
        cmd.Parameters.AddWithValue("gc", (object?)item.GcId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("task", (object?)item.TaskId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("summary", item.ValidationSummary);
        cmd.Parameters.AddWithValue("agent", (object?)item.AgentId ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(IReadOnlyCollection<Guid> writeIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(writeIds);
        if (writeIds.Count == 0)
        {
            return;
        }

        await using var cmd = dataSource.CreateCommand("DELETE FROM constellation_memory_spool WHERE write_id = ANY(@ids)");
        cmd.Parameters.AddWithValue("ids", writeIds.ToArray());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MemoryWriteItem>> ReadAllAsync(CancellationToken ct) =>
        [.. (await ReadAsync(quarantined: false, ct).ConfigureAwait(false)).Select(r => r.Item)];

    /// <inheritdoc />
    public async Task QuarantineAsync(IReadOnlyCollection<Guid> writeIds, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(writeIds);
        ArgumentException.ThrowIfNullOrEmpty(reason);
        if (writeIds.Count == 0)
        {
            return;
        }

        await using var cmd = dataSource.CreateCommand(
            "UPDATE constellation_memory_spool SET quarantined_at = now(), quarantine_reason = @reason WHERE write_id = ANY(@ids) AND quarantined_at IS NULL");
        cmd.Parameters.AddWithValue("ids", writeIds.ToArray());
        cmd.Parameters.AddWithValue("reason", reason);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<QuarantinedMemoryWrite>> ReadQuarantinedAsync(CancellationToken ct) =>
        [.. (await ReadAsync(quarantined: true, ct).ConfigureAwait(false)).Select(r => new QuarantinedMemoryWrite(r.Item, r.Reason ?? string.Empty))];

    private async Task<List<(MemoryWriteItem Item, string? Reason)>> ReadAsync(bool quarantined, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT write_id, path, content, gc_id, task_id, validation_summary, content_ct, content_nonce, content_key_id, agent_id, quarantine_reason FROM constellation_memory_spool WHERE (quarantined_at IS NOT NULL) = @q ORDER BY seq");
        cmd.Parameters.AddWithValue("q", quarantined);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var items = new List<(MemoryWriteItem, string?)>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var writeId = reader.GetGuid(0);
            // A row from before the seal migration still holds plain content until the batch commits.
            var content = reader.IsDBNull(6)
                ? reader.GetString(2)
                : Encoding.UTF8.GetString(await sealer.OpenAsync(
                    new SealedColumnValue(reader.GetFieldValue<byte[]>(6), reader.GetFieldValue<byte[]>(7), reader.GetGuid(8)), ContextFor(writeId), ct).ConfigureAwait(false));
            items.Add((
                new MemoryWriteItem(
                    writeId, reader.GetString(1), content,
                    reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5))
                { AgentId = reader.IsDBNull(9) ? null : reader.GetString(9) },
                reader.IsDBNull(10) ? null : reader.GetString(10)));
        }

        return items;
    }
}
