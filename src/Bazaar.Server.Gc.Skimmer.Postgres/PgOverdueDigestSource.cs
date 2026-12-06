using Bazaar.Server.Skimmer.Promotion;
using Npgsql;

namespace Bazaar.Server.Gc.Skimmer.Postgres;

/// <summary>
/// The <see cref="IOverdueDigestSource"/> over the agent inbox (doc 13, "Failure"). It only reads: a digest item (<c>gc_digest</c>, still
/// <c>pending</c>) enqueued before the cutoff, with no <c>skimmer_promoted</c> row for the same (agent, GC, seq) yet. Excluding the
/// already-promoted ones keeps a sweep from listing the same items forever. The wake itself is written through the inbox store, never here.
/// </summary>
public sealed class PgOverdueDigestSource(NpgsqlDataSource dataSource) : IOverdueDigestSource
{
    private const string _sql = """
        SELECT d.agent_id, d.gc_id, d.gc_seq
        FROM inbox_item d
        WHERE d.kind = 'gc_digest' AND d.state = 'pending' AND d.gc_id IS NOT NULL AND d.created_at <= $1
          AND NOT (d.agent_id = ANY($3))
          AND NOT EXISTS (SELECT 1 FROM inbox_item p
                          WHERE p.agent_id = d.agent_id AND p.gc_id = d.gc_id AND p.gc_seq = d.gc_seq AND p.kind = 'skimmer_promoted')
        ORDER BY d.created_at, d.inbox_item_id
        LIMIT $2
        """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<OverdueDigestItem>> ListOverdueAsync(
        DateTimeOffset createdBefore, int limit, IReadOnlyCollection<Guid> excludedAgents, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(excludedAgents);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        await using var cmd = dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = createdBefore });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
        cmd.Parameters.Add(new NpgsqlParameter<Guid[]> { TypedValue = [.. excludedAgents] });
        var result = new List<OverdueDigestItem>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new OverdueDigestItem(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2)));
        }

        return result;
    }
}
