using Cdax.Core;
using Npgsql;

namespace Bazaar.Server.Watchdog.Postgres;

/// <summary>A version one instance has run (table <c>watchdog_version_seen</c>).</summary>
public sealed record SeenVersion(string ServiceId, string InstanceId, string Version, DateTimeOffset FirstSeen, DateTimeOffset LastSeen);

/// <summary>
/// Read side of the stored watchdog history (doc 75 section 5.10): the recent events of a service, newest first, and the versions an
/// instance has run. The reason of an event is not stored, so <see cref="WatchdogEvent.Reason"/> is always null here.
/// </summary>
public sealed class PostgresWatchdogEventReader(NpgsqlDataSource dataSource)
{
    private const int _maxCount = 1000;
    private const string _recent =
        "SELECT kind, service_id, instance_id, version, silent_for_s, actor, at FROM watchdog_event WHERE service_id = $1 ORDER BY at DESC, id DESC LIMIT $2";
    private const string _versions =
        "SELECT service_id, instance_id, version, first_seen, last_seen FROM watchdog_version_seen WHERE service_id = $1 ORDER BY first_seen, instance_id, version";

    /// <summary>The most recent events of a service, newest first. <paramref name="count"/> is clamped to 1 through 1000.</summary>
    public async Task<IReadOnlyList<WatchdogEvent>> RecentAsync(string serviceId, int count, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceId);
        await using var cmd = dataSource.CreateCommand(_recent);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = serviceId });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = Math.Clamp(count, 1, _maxCount) });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<WatchdogEvent>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new WatchdogEvent(
                reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4), Principal.Parse(reader.GetString(5)), reader.GetFieldValue<DateTimeOffset>(6)));
        }

        return list;
    }

    /// <summary>The versions every instance of a service has run, oldest first.</summary>
    public async Task<IReadOnlyList<SeenVersion>> VersionsSeenAsync(string serviceId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceId);
        await using var cmd = dataSource.CreateCommand(_versions);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = serviceId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<SeenVersion>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new SeenVersion(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3), reader.GetFieldValue<DateTimeOffset>(4)));
        }

        return list;
    }
}
