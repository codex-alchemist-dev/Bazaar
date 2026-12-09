using Bazaar.Server.Agents.Data;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Npgsql;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>SQL-first access to <c>turn</c> (doc 06, "Turn loop").</summary>
public sealed class TurnRepository(NpgsqlDataSource dataSource, IColumnSealer sealer) : ITurnStore
{
    /// <summary>The seal context of a context manifest (doc 63 section 9, class A): bound to the table, column and the turn's id, so a value cannot be moved.</summary>
    public static ColumnSealContext ContextFor(Guid turnId) =>
        new("turn", "context_manifest", turnId.ToString("D"), "agent-turn");

    /// <summary>How the privileged backfill seals manifests written before migration agent_turns/0005.</summary>
    public static CompositeColumnBackfillSpec BackfillSpec { get; } = new(
        "turn", ["turn_id"], "context_manifest", "context_manifest_ct", "context_manifest_nonce", "context_manifest_key_id",
        [],
        (key, _) => new ColumnSealContext("turn", "context_manifest", key[0], "agent-turn"));

    /// <summary>Starts a turn in <see cref="TurnStatus.Running"/>. Returns its id.</summary>
    public async Task<Guid> StartAsync(TurnStart turn, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(turn);
        ArgumentException.ThrowIfNullOrWhiteSpace(turn.WakeReason);
        ArgumentOutOfRangeException.ThrowIfNegative(turn.Depth);
        if ((turn.ParentTurnId is null) != (turn.Depth == 0))
            throw new ArgumentException("A turn has a parent if and only if its depth is above zero.", nameof(turn));

        // The id is chosen here, not by the column default, because it is the row key of the manifest's seal context.
        var turnId = Guid.CreateVersion7();
        var sealedManifest = await SealedJson.SealAsync(sealer, turn.ManifestJson, ContextFor(turnId), ct).ConfigureAwait(false);
        await using var cmd = dataSource.CreateCommand("""
            INSERT INTO turn (turn_id, agent_id, session_id, role, parent_turn_id, depth, wake_reason,
                              context_manifest, context_manifest_ct, context_manifest_nonce, context_manifest_key_id)
            VALUES (@turn_id, @agent_id, @session_id, @role, @parent_turn_id, @depth, @wake_reason,
                    NULL, @context_manifest_ct, @context_manifest_nonce, @context_manifest_key_id)
            RETURNING turn_id
            """);
        cmd.Parameters.AddWithValue("turn_id", turnId);
        cmd.Parameters.AddWithValue("agent_id", turn.AgentId);
        cmd.Parameters.AddWithValue("session_id", turn.SessionId);
        cmd.Parameters.AddWithValue("role", AgentSql.ToDb(turn.Role));
        cmd.Parameters.AddWithValue("parent_turn_id", AgentSql.Nullable(turn.ParentTurnId));
        cmd.Parameters.AddWithValue("depth", turn.Depth);
        cmd.Parameters.AddWithValue("wake_reason", turn.WakeReason);
        SealedJson.AddParameters(cmd.Parameters, "context_manifest", sealedManifest);
        return (Guid)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    /// <summary>Ends a running turn with a final status. Returns false if the turn had already ended.</summary>
    public async Task<bool> EndAsync(Guid turnId, TurnStatus status, CancellationToken ct = default)
    {
        if (status == TurnStatus.Running)
            throw new ArgumentException("A turn ends in a final status, not Running.", nameof(status));

        await using var cmd = dataSource.CreateCommand("""
            UPDATE turn SET status = @status, ended_at = now()
            WHERE turn_id = @turn_id AND status = 'running'
            """);
        cmd.Parameters.AddWithValue("turn_id", turnId);
        cmd.Parameters.AddWithValue("status", AgentSql.ToDb(status));
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <summary>Stores the context manifest of a running turn. The runner calls this once the context is assembled. Returns false if the turn has ended.</summary>
    public async Task<bool> SetContextManifestAsync(Guid turnId, string manifestJson, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(manifestJson);
        var sealedManifest = await SealedJson.SealAsync(sealer, manifestJson, ContextFor(turnId), ct).ConfigureAwait(false);
        await using var cmd = dataSource.CreateCommand("""
            UPDATE turn SET context_manifest = NULL, context_manifest_ct = @context_manifest_ct,
                            context_manifest_nonce = @context_manifest_nonce, context_manifest_key_id = @context_manifest_key_id
            WHERE turn_id = @turn_id AND status = 'running'
            """);
        cmd.Parameters.AddWithValue("turn_id", turnId);
        SealedJson.AddParameters(cmd.Parameters, "context_manifest", sealedManifest);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    public async Task<TurnRecord?> GetAsync(Guid turnId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand($"{_selectSql} WHERE turn_id = @turn_id");
        cmd.Parameters.AddWithValue("turn_id", turnId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? await ReadAsync(reader, ct).ConfigureAwait(false) : null;
    }

    /// <summary>Turns still marked running for an agent. Crash recovery reads these (doc 06).</summary>
    public async Task<IReadOnlyList<TurnRecord>> ListRunningAsync(Guid agentId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand($"{_selectSql} WHERE agent_id = @agent_id AND status = 'running' ORDER BY started_at, turn_id");
        cmd.Parameters.AddWithValue("agent_id", agentId);
        var result = new List<TurnRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            result.Add(await ReadAsync(reader, ct).ConfigureAwait(false));
        return result;
    }

    private const string _selectSql = """
        SELECT turn_id, agent_id, session_id, role, parent_turn_id, depth, wake_reason, status, started_at, ended_at,
               context_manifest::text, context_manifest_ct, context_manifest_nonce, context_manifest_key_id
        FROM turn
        """;

    private async Task<TurnRecord> ReadAsync(NpgsqlDataReader r, CancellationToken ct) => new(
        r.GetGuid(0),
        r.GetGuid(1),
        r.GetGuid(2),
        AgentSql.FromDb<TurnRole>(r.GetString(3)),
        r.IsDBNull(4) ? null : r.GetGuid(4),
        r.GetInt32(5),
        r.GetString(6),
        AgentSql.FromDb<TurnStatus>(r.GetString(7)),
        r.GetFieldValue<DateTimeOffset>(8),
        r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9),
        await SealedJson.ReadAsync(sealer, r, 10, 11, ContextFor(r.GetGuid(0)), ct).ConfigureAwait(false) ?? "{}");
}
