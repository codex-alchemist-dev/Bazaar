using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.ColumnSeal;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>
/// The Postgres <see cref="IRyuseiEventSource"/>: the <c>gc_event</c> and <c>task_events</c> reads behind the event listener, and
/// its own <c>LISTEN</c> connection (the GC wake source listens only to <c>gc</c>).
/// </summary>
public sealed class PgRyuseiEventSource(NpgsqlDataSource dataSource, IColumnSealer sealer) : IRyuseiEventSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<RyuseiGcEventRow>> ReadGcEventsAsync(Guid gcId, long afterSeq, long throughSeq, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("""
            SELECT seq, kind, author_kind, author_id FROM gc_event
            WHERE gc_id = @gc_id AND seq > @from AND seq <= @to
            ORDER BY seq
            """);
        cmd.Parameters.AddWithValue("gc_id", gcId);
        cmd.Parameters.AddWithValue("from", afterSeq);
        cmd.Parameters.AddWithValue("to", throughSeq);
        var rows = new List<RyuseiGcEventRow>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new RyuseiGcEventRow(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetGuid(3)));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, long>> ReadGcHeadsAsync(Guid[] gcIds, CancellationToken ct)
    {
        var heads = new Dictionary<Guid, long>();
        if (gcIds.Length == 0)
        {
            return heads;
        }

        await using var cmd = dataSource.CreateCommand("SELECT gc_id, head_seq FROM gc WHERE gc_id = ANY(@gc_ids)");
        cmd.Parameters.AddWithValue("gc_ids", gcIds);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            heads[reader.GetGuid(0)] = reader.GetInt64(1);
        }

        return heads;
    }

    /// <inheritdoc />
    public async Task<RyuseiTaskEventRow?> ReadTaskEventAsync(long seq, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("""
            SELECT e.kind, e.task_id, t.project_id, e.payload::text, e.payload_ct, e.payload_nonce, e.payload_key_id
            FROM task_events AS e
            JOIN tasks AS t ON t.id = e.task_id
            WHERE e.seq = @seq
            """);
        cmd.Parameters.AddWithValue("seq", seq);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var taskId = reader.GetGuid(1);
        return new RyuseiTaskEventRow(
            reader.GetString(0), taskId, reader.GetGuid(2),
            await TaskEventRepository.ReadPayloadAsync(sealer, reader, 3, 4, seq, taskId, ct).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task ListenAsync(
        string channel,
        Action<string> onNotification,
        Action<TimeSpan, Exception> onConnectionLost,
        GcListenerOptions options,
        TimeProvider time,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(onNotification);
        ArgumentNullException.ThrowIfNull(onConnectionLost);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);

        var delay = options.ReconnectMin;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
                conn.Notification += (_, e) => onNotification(e.Payload);
                await using (var listen = new NpgsqlCommand($"LISTEN {channel}", conn))
                {
                    await listen.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                delay = options.ReconnectMin;
                await HoldAsync(conn, options, time, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Any failure drops the connection and reconnects with backoff. Only shutdown ends this loop.
                onConnectionLost(delay, ex);
            }

            try
            {
                await Task.Delay(delay, time, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }

            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, options.ReconnectMax.Ticks));
        }
    }

    // Waits for notifications; each idle heartbeat runs a trivial query so a dead socket raises instead of hanging.
    private static async Task HoldAsync(NpgsqlConnection conn, GcListenerOptions options, TimeProvider time, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var beat = new CancellationTokenSource(options.Heartbeat, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, beat.Token);
            try
            {
                await conn.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await using var ping = new NpgsqlCommand("SELECT 1", conn);
                await ping.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
    }
}
