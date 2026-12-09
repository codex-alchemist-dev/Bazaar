using Bazaar.Server.Agents.Data;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Npgsql;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>
/// SQL-first access to <c>turn_step</c>. A step is written as pending before the action it describes, then completed
/// in place. Recovery marks an unfinished step abandoned (safe to re-issue) or unknown (the model is told).
/// </summary>
public sealed class TurnStepRepository(NpgsqlDataSource dataSource, IColumnSealer sealer) : ITurnStepStore
{
    /// <summary>The seal context of a step response (doc 63 section 9, class A): bound to the table, column and the step's own key, so a value cannot be moved.</summary>
    public static ColumnSealContext ContextFor(Guid turnId, int n) =>
        new("turn_step", "response", turnId.ToString("D") + ":" + n.ToString(System.Globalization.CultureInfo.InvariantCulture), "agent-turn");

    /// <summary>How the privileged backfill seals responses written before migration agent_turns/0004.</summary>
    public static CompositeColumnBackfillSpec BackfillSpec { get; } = new(
        "turn_step", ["turn_id", "n"], "response", "response_ct", "response_nonce", "response_key_id",
        [],
        (key, _) => new ColumnSealContext("turn_step", "response", key[0] + ":" + key[1], "agent-turn"));

    /// <summary>Writes a pending step with the next step number for the turn. Returns that number.</summary>
    public async Task<int> BeginAsync(
        Guid turnId, TurnStepKind kind, string requestHash, bool idempotent = false, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        await using var cmd = dataSource.CreateCommand("""
            INSERT INTO turn_step (turn_id, n, kind, status, request_hash, idempotent)
            VALUES (@turn_id,
                    (SELECT COALESCE(MAX(n), 0) + 1 FROM turn_step WHERE turn_id = @turn_id),
                    @kind, 'pending', @request_hash, @idempotent)
            RETURNING n
            """);
        cmd.Parameters.AddWithValue("turn_id", turnId);
        cmd.Parameters.AddWithValue("kind", AgentSql.ToDb(kind));
        cmd.Parameters.AddWithValue("request_hash", requestHash);
        cmd.Parameters.AddWithValue("idempotent", idempotent);
        return (int)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    /// <summary>Completes a pending step with its response. Returns false if the step is not pending.</summary>
    public async Task<bool> CompleteAsync(Guid turnId, int n, string responseJson, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(responseJson);
        var sealedResponse = await SealedJson.SealAsync(sealer, responseJson, ContextFor(turnId, n), ct).ConfigureAwait(false);
        await using var cmd = dataSource.CreateCommand("""
            UPDATE turn_step SET status = 'completed', response = NULL, response_ct = @response_ct, response_nonce = @response_nonce,
                                 response_key_id = @response_key_id, completed_at = now()
            WHERE turn_id = @turn_id AND n = @n AND status = 'pending'
            """);
        cmd.Parameters.AddWithValue("turn_id", turnId);
        cmd.Parameters.AddWithValue("n", n);
        SealedJson.AddParameters(cmd.Parameters, "response", sealedResponse);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <summary>Marks a pending step abandoned or unknown. Returns false if the step is not pending.</summary>
    public async Task<bool> MarkUnfinishedAsync(Guid turnId, int n, TurnStepStatus status, CancellationToken ct = default)
    {
        if (status is not (TurnStepStatus.Abandoned or TurnStepStatus.Unknown))
            throw new ArgumentException("Only abandoned or unknown can mark an unfinished step.", nameof(status));

        await using var cmd = dataSource.CreateCommand("""
            UPDATE turn_step SET status = @status
            WHERE turn_id = @turn_id AND n = @n AND status = 'pending'
            """);
        cmd.Parameters.AddWithValue("turn_id", turnId);
        cmd.Parameters.AddWithValue("n", n);
        cmd.Parameters.AddWithValue("status", AgentSql.ToDb(status));
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <summary>
    /// The response of a completed model step with this request hash, taken from an abandoned turn of the same agent
    /// (doc 06, "Concurrency and recovery"). Recovery re-issues an in-flight model call only when it did not finish, so a
    /// finished one is reused instead of called again. Returns null when no such step exists.
    /// </summary>
    public async Task<string?> FindAbandonedModelResponseAsync(Guid agentId, string requestHash, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        await using var cmd = dataSource.CreateCommand("""
            SELECT s.turn_id, s.n, s.response::text, s.response_ct, s.response_nonce, s.response_key_id
            FROM turn_step AS s
            JOIN turn AS t ON t.turn_id = s.turn_id
            WHERE t.agent_id = @agent_id AND t.status = 'abandoned'
              AND s.kind = 'model' AND s.status = 'completed' AND s.request_hash = @request_hash
            ORDER BY s.completed_at DESC, s.turn_id, s.n
            LIMIT 1
            """);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        cmd.Parameters.AddWithValue("request_hash", requestHash);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;

        return await SealedJson.ReadAsync(sealer, reader, 2, 3, ContextFor(reader.GetGuid(0), reader.GetInt32(1)), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The newest tool step with this request hash in an abandoned turn of the same agent (doc 06, "Concurrency and recovery").
    /// Recovery has already settled those steps: a completed one is reused, an unknown one is reported to the model, and an
    /// abandoned idempotent one is run again. Returns null when no such step exists.
    /// </summary>
    public async Task<TurnStepRecord?> FindAbandonedToolStepAsync(Guid agentId, string requestHash, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        await using var cmd = dataSource.CreateCommand("""
            SELECT s.turn_id, s.n, s.kind, s.status, s.request_hash, s.response::text, s.idempotent, s.started_at, s.completed_at, s.response_ct, s.response_nonce, s.response_key_id
            FROM turn_step AS s
            JOIN turn AS t ON t.turn_id = s.turn_id
            WHERE t.agent_id = @agent_id AND t.status = 'abandoned'
              AND s.kind = 'tool' AND s.request_hash = @request_hash
            ORDER BY s.started_at DESC, s.turn_id, s.n
            LIMIT 1
            """);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        cmd.Parameters.AddWithValue("request_hash", requestHash);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;

        return await ReadRecordAsync(reader, ct).ConfigureAwait(false);
    }

    /// <summary>All steps of a turn in step order.</summary>
    public async Task<IReadOnlyList<TurnStepRecord>> ListAsync(Guid turnId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("""
            SELECT turn_id, n, kind, status, request_hash, response::text, idempotent, started_at, completed_at, response_ct, response_nonce, response_key_id
            FROM turn_step WHERE turn_id = @turn_id ORDER BY n
            """);
        cmd.Parameters.AddWithValue("turn_id", turnId);
        var result = new List<TurnStepRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(await ReadRecordAsync(reader, ct).ConfigureAwait(false));
        }

        return result;
    }

    // Columns: turn_id, n, kind, status, request_hash, response (plain text), idempotent, started_at, completed_at, then the three sealed response columns.
    private async Task<TurnStepRecord> ReadRecordAsync(NpgsqlDataReader reader, CancellationToken ct)
    {
        var turnId = reader.GetGuid(0);
        var n = reader.GetInt32(1);
        return new TurnStepRecord(
            turnId,
            n,
            AgentSql.FromDb<TurnStepKind>(reader.GetString(2)),
            AgentSql.FromDb<TurnStepStatus>(reader.GetString(3)),
            reader.GetString(4),
            await SealedJson.ReadAsync(sealer, reader, 5, 9, ContextFor(turnId, n), ct).ConfigureAwait(false),
            reader.GetBoolean(6),
            reader.GetFieldValue<DateTimeOffset>(7),
            reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8));
    }
}
