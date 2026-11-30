using Bazaar.Server.Skimmer.Data;
using Npgsql;

namespace Bazaar.Server.Skimmer.Postgres;

/// <summary>
/// Bounded deletes on the derived <c>gate_labels</c> and <c>wake_decisions</c> tables (doc 13, "Retention" [PROPOSED]). Neither table is
/// the GC log: the foreign key to <c>gc_event</c> points from the decision to the event, so deleting a decision never touches the log.
/// </summary>
public sealed class SkimmerRetentionRepository(NpgsqlDataSource dataSource) : ISkimmerRetentionStore
{
    private const string _pruneLabelsSql = """
        WITH doomed AS (
            SELECT l.id FROM gate_labels l
            JOIN wake_decisions d ON d.id = l.decision_id
            WHERE l.created_at < @cutoff AND d.created_at < @cutoff
            ORDER BY l.created_at, l.id
            LIMIT @batch
            FOR UPDATE OF l SKIP LOCKED)
        DELETE FROM gate_labels g USING doomed WHERE g.id = doomed.id
        """;

    // A decision with any label is kept (the foreign key is RESTRICT as well), so a label is pruned first and its decision later.
    private const string _pruneDecisionsSql = """
        WITH doomed AS (
            SELECT d.id FROM wake_decisions d
            WHERE d.created_at < @cutoff
              AND NOT EXISTS (SELECT 1 FROM gate_labels l WHERE l.decision_id = d.id)
            ORDER BY d.created_at, d.id
            LIMIT @batch
            FOR UPDATE OF d SKIP LOCKED)
        DELETE FROM wake_decisions w USING doomed WHERE w.id = doomed.id
        """;

    /// <inheritdoc />
    public Task<int> PruneLabelsAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct) =>
        RunAsync(_pruneLabelsSql, cutoff, batchSize, ct);

    /// <inheritdoc />
    public Task<int> PruneDecisionsAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct) =>
        RunAsync(_pruneDecisionsSql, cutoff, batchSize, ct);

    private async Task<int> RunAsync(string sql, DateTimeOffset cutoff, int batchSize, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        await using var cmd = dataSource.CreateCommand(sql);
        cmd.Parameters.AddWithValue("cutoff", cutoff);
        cmd.Parameters.AddWithValue("batch", batchSize);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
