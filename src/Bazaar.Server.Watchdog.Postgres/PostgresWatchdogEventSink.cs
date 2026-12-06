using Npgsql;

namespace Bazaar.Server.Watchdog.Postgres;

/// <summary>
/// Writes every watchdog event to <c>watchdog_event</c> (doc 75 section 5.10, migration <c>watchdog/0001_watchdog.sql</c>) and, when
/// the event names an instance and a version, records that the version was seen in <c>watchdog_version_seen</c> (first and last
/// time). Only transitions are written, never kicks, and the actor is the event's <see cref="Cdax.Core.Principal"/> in
/// <c>kind:id</c> text. The free-text reason is not stored: the table has no column for it, and the audit sink keeps it. A failing
/// write throws; the detector isolates every sink, so this never stops the others.
/// </summary>
public sealed class PostgresWatchdogEventSink(NpgsqlDataSource dataSource) : IWatchdogEventSink
{
    private const string _insertEvent =
        "INSERT INTO watchdog_event (at, service_id, instance_id, kind, version, silent_for_s, actor) VALUES ($1, $2, $3, $4, $5, $6, $7)";
    private const string _seen =
        "INSERT INTO watchdog_version_seen (service_id, instance_id, version, first_seen, last_seen) VALUES ($1, $2, $3, $4, $4) " +
        "ON CONFLICT (service_id, instance_id, version) DO UPDATE SET last_seen = GREATEST(watchdog_version_seen.last_seen, EXCLUDED.last_seen), " +
        "first_seen = LEAST(watchdog_version_seen.first_seen, EXCLUDED.first_seen)";

    /// <inheritdoc />
    public async ValueTask PublishAsync(WatchdogEvent evt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentException.ThrowIfNullOrWhiteSpace(evt.Kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(evt.ServiceId);
        var at = Micros(evt.At);

        await using var batch = dataSource.CreateBatch();
        var insert = new NpgsqlBatchCommand(_insertEvent);
        insert.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = at });
        insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = evt.ServiceId });
        insert.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = evt.InstanceId });
        insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = evt.Kind });
        insert.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = evt.Version });
        insert.Parameters.Add(new NpgsqlParameter<int?> { TypedValue = SilentSeconds(evt.SilentForSeconds) });
        insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = evt.Actor.ToString() });
        batch.BatchCommands.Add(insert);

        if (!string.IsNullOrWhiteSpace(evt.InstanceId) && !string.IsNullOrWhiteSpace(evt.Version))
        {
            var seen = new NpgsqlBatchCommand(_seen);
            seen.Parameters.Add(new NpgsqlParameter<string> { TypedValue = evt.ServiceId });
            seen.Parameters.Add(new NpgsqlParameter<string> { TypedValue = evt.InstanceId });
            seen.Parameters.Add(new NpgsqlParameter<string> { TypedValue = evt.Version });
            seen.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = at });
            batch.BatchCommands.Add(seen);
        }

        await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal static DateTimeOffset Micros(DateTimeOffset value) => new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);

    private static int? SilentSeconds(double? seconds) =>
        seconds is { } s && !double.IsNaN(s) ? (int)Math.Clamp(Math.Round(s), 0, int.MaxValue) : null;
}
