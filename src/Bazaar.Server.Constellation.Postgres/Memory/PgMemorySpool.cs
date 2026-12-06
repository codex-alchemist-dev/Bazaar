using Bazaar.Server.Constellation.Memory.Write;
using Npgsql;

namespace Bazaar.Server.Constellation.Memory;

/// <summary>
/// The durable <see cref="IMemorySpool"/> (docs/design/08-memory-system.md section 3), over <c>constellation_memory_spool</c>. An append of a
/// write id that is already stored changes nothing, so a retry is safe. Reads return writes in insertion order.
/// </summary>
public sealed class PgMemorySpool(NpgsqlDataSource dataSource) : IMemorySpool
{
    /// <inheritdoc />
    public async Task AppendAsync(MemoryWriteItem item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        await using var cmd = dataSource.CreateCommand("""
            INSERT INTO constellation_memory_spool (write_id, path, content, gc_id, task_id, validation_summary)
            VALUES (@id, @path, @content, @gc, @task, @summary)
            ON CONFLICT (write_id) DO NOTHING
            """);
        cmd.Parameters.AddWithValue("id", item.WriteId);
        cmd.Parameters.AddWithValue("path", item.Path);
        cmd.Parameters.AddWithValue("content", item.Content);
        cmd.Parameters.AddWithValue("gc", (object?)item.GcId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("task", (object?)item.TaskId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("summary", item.ValidationSummary);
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
    public async Task<IReadOnlyList<MemoryWriteItem>> ReadAllAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT write_id, path, content, gc_id, task_id, validation_summary FROM constellation_memory_spool ORDER BY seq");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var items = new List<MemoryWriteItem>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(new MemoryWriteItem(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5)));
        }

        return items;
    }
}
