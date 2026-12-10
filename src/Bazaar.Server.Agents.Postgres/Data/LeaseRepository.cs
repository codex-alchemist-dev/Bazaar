using Bazaar.Server.Agents.Data;
using Npgsql;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>
/// The per-agent lease (doc 06, "Concurrency and recovery"): one row per agent, so at most one active turn.
/// Expiry is compared with database <c>now()</c>. A lease is taken only when free or expired.
/// </summary>
public sealed class LeaseRepository(NpgsqlDataSource dataSource) : ILeaseStore
{
    /// <summary>
    /// Takes the lease if it is free or expired. Returns false while another holder's lease is live. An expired row is taken over only after its holder is
    /// recovered in the same transaction (running turns abandoned, unfinished steps marked, claimed inbox items back to pending; doc 06, "Slow turns and
    /// crashed turns"): otherwise the new wake would take the row before the <c>agent.lease_recovery</c> job saw it and the dead turn would stay running.
    /// </summary>
    public async Task<bool> TryAcquireAsync(Guid agentId, string holder, TimeSpan duration, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(holder);
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        // The DELETE locks an expired row. A concurrent taker waits for it, then finds a live row and loses.
        string? previous = null;
        await using (var delete = new NpgsqlCommand("DELETE FROM agent_lease WHERE agent_id = @agent_id AND expires_at <= now() RETURNING holder", connection, tx))
        {
            delete.Parameters.AddWithValue("agent_id", agentId);
            previous = await delete.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }

        if (previous is not null)
            await AgentLeaseRecovery.RecoverHolderAsync(connection, tx, agentId, previous, ct).ConfigureAwait(false);

        bool acquired;
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO agent_lease (agent_id, holder, acquired_at, expires_at)
            VALUES (@agent_id, @holder, now(), now() + make_interval(secs => @seconds))
            ON CONFLICT (agent_id) DO NOTHING
            RETURNING agent_id
            """, connection, tx))
        {
            insert.Parameters.AddWithValue("agent_id", agentId);
            insert.Parameters.AddWithValue("holder", holder);
            insert.Parameters.AddWithValue("seconds", duration.TotalSeconds);
            acquired = await insert.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return acquired;
    }

    /// <summary>Extends a live lease held by <paramref name="holder"/>. Returns false if the lease expired or moved.</summary>
    public async Task<bool> RenewAsync(Guid agentId, string holder, TimeSpan duration, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("""
            UPDATE agent_lease SET expires_at = now() + make_interval(secs => @seconds)
            WHERE agent_id = @agent_id AND holder = @holder AND expires_at > now()
            """);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        cmd.Parameters.AddWithValue("holder", holder);
        cmd.Parameters.AddWithValue("seconds", duration.TotalSeconds);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <summary>Releases the lease if <paramref name="holder"/> still holds it.</summary>
    public async Task<bool> ReleaseAsync(Guid agentId, string holder, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("DELETE FROM agent_lease WHERE agent_id = @agent_id AND holder = @holder");
        cmd.Parameters.AddWithValue("agent_id", agentId);
        cmd.Parameters.AddWithValue("holder", holder);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    public async Task<LeaseRecord?> GetAsync(Guid agentId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT agent_id, holder, acquired_at, expires_at FROM agent_lease WHERE agent_id = @agent_id");
        cmd.Parameters.AddWithValue("agent_id", agentId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return new LeaseRecord(
            reader.GetGuid(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateTimeOffset>(3));
    }
}
