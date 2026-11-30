using Bazaar.Server.Skimmer.Data;
using Npgsql;

namespace Bazaar.Server.Skimmer.Postgres;

/// <summary>SQL-first access to <c>gate_labels</c> (doc 13, "Measurement" and "Feedback"). Labels are append-only in practice: this repository never updates or deletes.</summary>
public sealed class GateLabelRepository(NpgsqlDataSource dataSource) : IGateLabelStore, IShadowLabelSource
{
    private const string _insertSql = """
        INSERT INTO gate_labels (id, decision_id, label, source, labeller) VALUES (@id, @decision_id, @label, @source, @labeller)
        """;

    /// <summary>Adds one label to a decision.</summary>
    public async Task InsertAsync(NewGateLabel label, NpgsqlTransaction? tx = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(label);
        await using var cmd = SkimmerCommands.Create(dataSource, tx, _insertSql);
        cmd.Parameters.AddWithValue("id", label.Id);
        cmd.Parameters.AddWithValue("decision_id", label.DecisionId);
        cmd.Parameters.AddWithValue("label", label.Label);
        cmd.Parameters.AddWithValue("source", label.Source);
        cmd.Parameters.AddWithValue("labeller", label.Labeller);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    Task IGateLabelStore.InsertAsync(NewGateLabel label, CancellationToken ct) => InsertAsync(label, ct: ct);

    /// <summary>The labels on one decision, oldest first.</summary>
    public async Task<IReadOnlyList<GateLabelRecord>> ListForDecisionAsync(Guid decisionId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("""
            SELECT id, decision_id, label, source, labeller, created_at FROM gate_labels
            WHERE decision_id = @decision_id
            ORDER BY created_at, id
            """);
        cmd.Parameters.AddWithValue("decision_id", decisionId);
        var result = new List<GateLabelRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new GateLabelRecord(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetGuid(4),
                reader.GetFieldValue<DateTimeOffset>(5)));
        }

        return result;
    }

    // The strongest label per decision: owner review, then outcome, then agent flag; the newest within a source. Labels that say neither
    // "should wake" nor "should defer" are skipped here and in ShouldWakeOf, so a stray text never counts.
    private const string _labelledSql = """
        SELECT d.id, d.gc_id, d.seq, d.agent_id, d.path, d.decision, d.shadow, d.score_bp, d.category, d.model_id, d.prompt_version, d.created_at,
               l.label
        FROM wake_decisions d
        CROSS JOIN LATERAL (
            SELECT label FROM gate_labels
            WHERE decision_id = d.id AND label IN ('missed', 'false_wake', 'should_wake', 'should_defer')
            ORDER BY CASE source WHEN 'owner_review' THEN 0 WHEN 'outcome' THEN 1 ELSE 2 END, created_at DESC, id DESC
            LIMIT 1) l
        WHERE d.shadow
        ORDER BY d.created_at, d.id
        """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<LabelledWakeDecision>> ListLabelledShadowAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_labelledSql);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var result = new List<LabelledWakeDecision>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var shouldWake = reader.GetString(12) is "missed" or "should_wake";
            result.Add(new LabelledWakeDecision(
                new WakeDecisionRecord(
                    reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2), reader.GetGuid(3), reader.GetString(4), reader.GetString(5),
                    reader.GetBoolean(6), reader.IsDBNull(7) ? null : reader.GetInt32(7), reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9), reader.GetString(10), reader.GetFieldValue<DateTimeOffset>(11)),
                shouldWake));
        }

        return result;
    }
}
