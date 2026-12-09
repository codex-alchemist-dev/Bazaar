using Npgsql;

namespace Bazaar.Server.Interrupts.Postgres;

/// <summary>
/// SQL-first link between an interrupt frame and the turn it suspended (doc 24 section 3). Every statement is one conditional UPDATE or a
/// read, so two runtimes cannot both claim a frame, and a restarted host sees the same rows. The request JSON is opaque to this store.
/// </summary>
public sealed class InterruptResumeStore(NpgsqlDataSource dataSource, InterruptStackService stack) : IInterruptResumeStore
{
    private const string _unclaimedSql = """
        SELECT id FROM interrupt_frame
        WHERE agent_id = @agent_id AND state = 'active' AND resume_turn_id IS NULL
        """;

    private const string _recordSql = """
        UPDATE interrupt_frame SET resume_turn_id = @turn_id, resume_request = @request, version = version + 1
        WHERE id = @id AND agent_id = @agent_id AND state = 'active' AND resume_turn_id IS NULL
        """;

    private const string _dueSql = """
        SELECT id, agent_id, resume_turn_id, resume_request FROM interrupt_frame
        WHERE resume_turn_id IS NOT NULL AND resume_request IS NOT NULL AND resumed_at IS NULL AND state IN ('done', 'cancelled')
          AND (@agent_id::uuid IS NULL OR agent_id = @agent_id::uuid)
        ORDER BY pushed_at, id
        """;

    private const string _markSql = """
        UPDATE interrupt_frame SET resumed_at = now(), version = version + 1
        WHERE id = @id AND resume_turn_id IS NOT NULL AND resumed_at IS NULL
        """;

    /// <inheritdoc />
    public async Task<InterruptFrame?> FindUnclaimedActiveAsync(Guid agentId, CancellationToken cancellationToken = default)
    {
        Guid? id = null;
        await using (var cmd = dataSource.CreateCommand(_unclaimedSql))
        {
            cmd.Parameters.AddWithValue("agent_id", agentId);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                id = reader.GetGuid(0);
        }

        if (id is null)
            return null;
        // The stack read opens the sealed reason, so the frame is read through the stack service, not rebuilt here.
        return (await stack.GetStackAsync(agentId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(f => f.Id == id);
    }

    /// <inheritdoc />
    public async Task<bool> RecordSuspendedAsync(Guid frameId, Guid agentId, Guid turnId, string requestJson, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestJson);
        await using var cmd = dataSource.CreateCommand(_recordSql);
        cmd.Parameters.AddWithValue("id", frameId);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        cmd.Parameters.AddWithValue("turn_id", turnId);
        cmd.Parameters.AddWithValue("request", requestJson);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SuspendedTurn>> ListDueAsync(Guid? agentId = null, CancellationToken cancellationToken = default)
    {
        await using var cmd = dataSource.CreateCommand(_dueSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid?>("agent_id", agentId));
        var due = new List<SuspendedTurn>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            due.Add(new SuspendedTurn(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3)));
        return due;
    }

    /// <inheritdoc />
    public async Task<bool> MarkResumedAsync(Guid frameId, CancellationToken cancellationToken = default)
    {
        await using var cmd = dataSource.CreateCommand(_markSql);
        cmd.Parameters.AddWithValue("id", frameId);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }
}
