using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>The Postgres <see cref="IReviveLedger"/> over table <c>revive_resume</c> (migration <c>ryusei/0005</c>).</summary>
public sealed class PgReviveLedger(NpgsqlDataSource dataSource) : IReviveLedger
{
    private const string _columns = "task_id, n, agent_id, card_version, at";

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviveRecord>> ListForTasksAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(taskIds);
        if (taskIds.Count == 0)
        {
            return [];
        }

        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM revive_resume WHERE task_id = ANY($1) ORDER BY at, n");
        cmd.Parameters.AddWithValue(taskIds.ToArray());
        return await ReadAsync(cmd, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviveRecord>> ListSinceAsync(DateTimeOffset since, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM revive_resume WHERE at >= $1 ORDER BY at, n");
        cmd.Parameters.AddWithValue(since);
        return await ReadAsync(cmd, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> TryAddAsync(ReviveRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO revive_resume (task_id, n, agent_id, card_version, at) VALUES ($1, $2, $3, $4, $5) ON CONFLICT (task_id, n) DO NOTHING");
        cmd.Parameters.AddWithValue(record.TaskId);
        cmd.Parameters.AddWithValue(record.N);
        cmd.Parameters.AddWithValue(record.AgentId);
        cmd.Parameters.AddWithValue(record.CardVersion);
        cmd.Parameters.AddWithValue(record.At);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    private static async Task<IReadOnlyList<ReviveRecord>> ReadAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        var rows = new List<ReviveRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new ReviveRecord(reader.GetGuid(0), reader.GetInt32(1), reader.GetGuid(2), reader.GetInt64(3), reader.GetFieldValue<DateTimeOffset>(4)));
        }

        return rows;
    }
}

/// <summary>The Postgres <see cref="ICardOfferExclusions"/> over table <c>card_offer_exclusion</c> (migration <c>ryusei/0005</c>).</summary>
public sealed class PgCardOfferExclusions(NpgsqlDataSource dataSource) : ICardOfferExclusions
{
    /// <inheritdoc />
    public async Task ExcludeAsync(Guid taskId, Guid agentId, DateTimeOffset until, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO card_offer_exclusion (task_id, agent_id, until) VALUES ($1, $2, $3) ON CONFLICT (task_id, agent_id) DO UPDATE SET until = EXCLUDED.until");
        cmd.Parameters.AddWithValue(taskId);
        cmd.Parameters.AddWithValue(agentId);
        cmd.Parameters.AddWithValue(until);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlySet<(Guid TaskId, Guid AgentId)>> ListActiveAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT task_id, agent_id FROM card_offer_exclusion WHERE until > $1");
        cmd.Parameters.AddWithValue(now);
        var result = new HashSet<(Guid, Guid)>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add((reader.GetGuid(0), reader.GetGuid(1)));
        }

        return result;
    }
}
