using Bazaar.Server.Constellation.Memory.Consolidation;
using Npgsql;

namespace Bazaar.Server.Constellation.Memory;

/// <summary>
/// The per-agent consolidation lock (docs/design/08-memory-system.md section 7.1): a session-level Postgres advisory lock held on one connection
/// until the lease is disposed. A second run for the same agent, on this host or another, does not get the lock. A host that dies releases it
/// when its connection closes.
/// </summary>
public sealed class PgConsolidationLock(NpgsqlDataSource dataSource) : IConsolidationLock
{
    private const string _keySql = "hashtextextended('memory-consolidation:' || @agent, 0)";

    /// <inheritdoc />
    public async Task<IDisposable?> TryAcquireAsync(string agentId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(agentId);
        var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            await using var cmd = new NpgsqlCommand($"SELECT pg_try_advisory_lock({_keySql})", connection);
            cmd.Parameters.AddWithValue("agent", agentId);
            if (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true)
            {
                return new Lease(connection, agentId);
            }
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await connection.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    private sealed class Lease(NpgsqlConnection connection, string agentId) : IDisposable
    {
        private NpgsqlConnection? _connection = connection;

        public void Dispose()
        {
            var held = Interlocked.Exchange(ref _connection, null);
            if (held is null)
            {
                return;
            }

            try
            {
                using var cmd = new NpgsqlCommand($"SELECT pg_advisory_unlock({_keySql})", held);
                cmd.Parameters.AddWithValue("agent", agentId);
                cmd.ExecuteScalar();
            }
            catch (NpgsqlException)
            {
                // A broken connection has already dropped its session locks.
            }
            finally
            {
                held.Dispose();
            }
        }
    }
}
