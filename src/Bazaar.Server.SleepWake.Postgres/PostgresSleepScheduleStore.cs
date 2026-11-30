using Cdax.Core;
using Npgsql;

namespace Bazaar.Server.SleepWake.Postgres;

/// <summary>
/// The durable <see cref="ISleepScheduleStore"/> (doc 75 section 5.10) over <c>sleep_schedule</c> (migration
/// <c>sleep_wake/0001_sleep_wake.sql</c>). Ids are the table's identity values, so they never repeat after a restart. An update
/// replaces the service, kind, spec, next wake and enabled flag; the creator is kept as first written. An update or a remove of an
/// unknown id does nothing, as in the session store.
/// </summary>
public sealed class PostgresSleepScheduleStore(NpgsqlDataSource dataSource) : ISleepScheduleStore
{
    private const string _add =
        "INSERT INTO sleep_schedule (service_id, kind, spec, next_wake_at, enabled, created_by) VALUES ($1, $2, $3, $4, $5, $6) RETURNING id";
    private const string _update =
        "UPDATE sleep_schedule SET service_id = $2, kind = $3, spec = $4, next_wake_at = $5, enabled = $6 WHERE id = $1";
    private const string _remove = "DELETE FROM sleep_schedule WHERE id = $1";
    private const string _list = "SELECT id, service_id, kind, spec, next_wake_at, enabled, created_by FROM sleep_schedule ORDER BY id";

    /// <inheritdoc />
    public async ValueTask<SleepScheduleEntry> AddAsync(SleepScheduleEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Validate(entry);
        await using var cmd = dataSource.CreateCommand(_add);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = entry.ServiceId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = KindName(entry.Kind) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = entry.Spec });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = Micros(entry.NextWakeAt) });
        cmd.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = entry.Enabled });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = entry.CreatedBy.ToString() });
        var id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        return entry with { Id = id, NextWakeAt = Micros(entry.NextWakeAt) };
    }

    /// <inheritdoc />
    public async ValueTask UpdateAsync(SleepScheduleEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Validate(entry);
        await using var cmd = dataSource.CreateCommand(_update);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = entry.Id });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = entry.ServiceId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = KindName(entry.Kind) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = entry.Spec });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = Micros(entry.NextWakeAt) });
        cmd.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = entry.Enabled });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask RemoveAsync(long id, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_remove);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = id });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SleepScheduleEntry>> ListAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_list);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<SleepScheduleEntry>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new SleepScheduleEntry(
                reader.GetInt64(0), reader.GetString(1), KindOf(reader.GetString(2)), reader.GetString(3),
                reader.GetFieldValue<DateTimeOffset>(4), reader.GetBoolean(5), Principal.Parse(reader.GetString(6))));
        }

        return list;
    }

    private static void Validate(SleepScheduleEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.ServiceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Spec);
        ArgumentNullException.ThrowIfNull(entry.CreatedBy);
    }

    // The check constraint of sleep_schedule.kind names kinds in snake case: DailyAt is daily_at.
    private static string KindName(SleepScheduleKind kind) => kind switch
    {
        SleepScheduleKind.DailyAt => "daily_at",
        SleepScheduleKind.Interval => "interval",
        SleepScheduleKind.Once => "once",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static SleepScheduleKind KindOf(string name) => name switch
    {
        "daily_at" => SleepScheduleKind.DailyAt,
        "interval" => SleepScheduleKind.Interval,
        "once" => SleepScheduleKind.Once,
        _ => throw new InvalidOperationException("A stored schedule has an unknown kind '" + name + "'."),
    };

    private static DateTimeOffset Micros(DateTimeOffset value) => new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);
}
