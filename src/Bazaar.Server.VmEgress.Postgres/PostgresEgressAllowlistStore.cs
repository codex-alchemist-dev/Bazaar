using System.Collections.Immutable;
using System.Net;
using Npgsql;

namespace Bazaar.Server.VmEgress.Postgres;

/// <summary>
/// SQL-first access to the egress allowlist and kill switch (this module's migration vm_egress/0001). Approved rules are one row per agent;
/// the block flag and its epoch are one row per agent. The two write operations that must be atomic are each one statement, so no
/// interleaving can split the flag from the epoch.
/// </summary>
public sealed class PostgresEgressAllowlistStore(NpgsqlDataSource dataSource) : IEgressAllowlistStore
{
    /// <inheritdoc />
    public async Task<EgressRules?> GetAsync(string agentId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT allowed_destinations, proxy_address, proxy_port FROM vm_egress_rules WHERE agent_id = @agent_id");
        cmd.Parameters.AddWithValue("agent_id", agentId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;

        var destinations = reader.GetFieldValue<string[]>(0);
        var proxyAddress = IPAddress.Parse(reader.GetString(1));
        var proxyPort = reader.GetInt32(2);
        return new EgressRules(ImmutableArray.Create(destinations), proxyAddress, proxyPort);
    }

    /// <inheritdoc />
    public async Task SaveAsync(string agentId, EgressRules rules, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rules);
        await using var cmd = dataSource.CreateCommand("""
            INSERT INTO vm_egress_rules (agent_id, allowed_destinations, proxy_address, proxy_port, updated_at)
            VALUES (@agent_id, @destinations, @proxy_address, @proxy_port, now())
            ON CONFLICT (agent_id) DO UPDATE SET
                allowed_destinations = EXCLUDED.allowed_destinations,
                proxy_address = EXCLUDED.proxy_address,
                proxy_port = EXCLUDED.proxy_port,
                updated_at = EXCLUDED.updated_at
            """);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        cmd.Parameters.AddWithValue("destinations", rules.AllowedDestinations.ToArray());
        cmd.Parameters.AddWithValue("proxy_address", rules.ProxyAddress.ToString());
        cmd.Parameters.AddWithValue("proxy_port", rules.ProxyPort);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> IsBlockedAsync(string agentId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("SELECT blocked FROM vm_egress_block WHERE agent_id = @agent_id");
        cmd.Parameters.AddWithValue("agent_id", agentId);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
    }

    /// <inheritdoc />
    public async Task<long> GetBlockEpochAsync(string agentId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("SELECT epoch FROM vm_egress_block WHERE agent_id = @agent_id");
        cmd.Parameters.AddWithValue("agent_id", agentId);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is long epoch ? epoch : 0L;
    }

    /// <inheritdoc />
    public async Task<long> BlockAsync(string agentId, CancellationToken ct = default)
    {
        // One statement: the flag is set and the epoch raised together, so a concurrent release sees either both old or both new.
        await using var cmd = dataSource.CreateCommand("""
            INSERT INTO vm_egress_block (agent_id, blocked, epoch, updated_at)
            VALUES (@agent_id, true, 1, now())
            ON CONFLICT (agent_id) DO UPDATE SET
                blocked = true,
                epoch = vm_egress_block.epoch + 1,
                updated_at = now()
            RETURNING epoch
            """);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        return (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    /// <inheritdoc />
    public async Task<bool> TryReleaseBlockAsync(string agentId, long expectedEpoch, CancellationToken ct = default)
    {
        // Compare-and-set: clears the flag only at the epoch the caller read. A newer block has raised the epoch, so the row does not match.
        await using var cmd = dataSource.CreateCommand("""
            UPDATE vm_egress_block SET blocked = false, updated_at = now()
            WHERE agent_id = @agent_id AND blocked AND epoch = @expected_epoch
            """);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        cmd.Parameters.AddWithValue("expected_epoch", expectedEpoch);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }
}
