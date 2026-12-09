using Npgsql;

namespace Bazaar.Host.Database.Postgres;

/// <summary>The Postgres instance lock: a session advisory lock on a dedicated connection.</summary>
public sealed class PostgresInstanceLock(IHostDataSource database) : IInstanceLock
{
    /// <summary>Advisory-lock key for the running host. Distinct from the migration run lock.</summary>
    /// <summary>Advisory-lock key for the running host. Public so tests can find the lock holder.</summary>
    public const long Key = 0x42415A494E535431; // "BAZINST1"

    private readonly SemaphoreSlim _gate = new(1, 1);
    private NpgsqlConnection? _connection;

    public bool IsHeld => _connection is { State: System.Data.ConnectionState.Open };

    public async Task<InstanceLockStatus> VerifyAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_connection is { } held)
            {
                try
                {
                    // Npgsql notices a dead socket only on use, so State alone says nothing after a restart or pg_terminate_backend.
                    await using var ping = new NpgsqlCommand("SELECT 1", held);
                    await ping.ExecuteScalarAsync(ct);
                    return InstanceLockStatus.Held;
                }
                catch (Exception ex) when (ex is NpgsqlException or System.IO.IOException or InvalidOperationException)
                {
                    // The session is gone and took the lock with it.
                    _connection = null;
                    await held.DisposeAsync();
                }
            }

            try
            {
                return await TryAcquireCoreAsync(ct) ? InstanceLockStatus.Held : InstanceLockStatus.TakenByAnother;
            }
            catch (Exception ex) when (ex is NpgsqlException or System.IO.IOException or TimeoutException)
            {
                return InstanceLockStatus.DatabaseUnavailable;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> TryAcquireAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await TryAcquireCoreAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> TryAcquireCoreAsync(CancellationToken ct)
    {
        if (IsHeld)
        {
            return true;
        }

        var dataSource = await database.GetAsync(ct);
        var connection = (NpgsqlConnection)await dataSource.OpenConnectionAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock($1)", connection) { Parameters = { new() { Value = Key } } };
            if ((bool)(await cmd.ExecuteScalarAsync(ct))!)
            {
                _connection = connection;
                return true;
            }
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return false;
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await ReleaseAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask ReleaseAsync()
    {
        var connection = Interlocked.Exchange(ref _connection, null);
        if (connection is not null)
        {
            // The connection returns to the pool and stays open, so release the session lock explicitly.
            try
            {
                await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", connection) { Parameters = { new() { Value = Key } } };
                await cmd.ExecuteNonQueryAsync();
            }
            catch (NpgsqlException)
            {
                // The session is gone, which has already released the lock.
            }

            await connection.DisposeAsync();
        }
    }
}
