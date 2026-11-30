using Cdax.Core;
using Npgsql;

namespace Bazaar.Server.SleepWake.Postgres;

/// <summary>
/// The durable <see cref="ISleepTransitionStore"/> (doc 75 section 5.10) over <c>sleep_transition</c> (migration
/// <c>sleep_wake/0001_sleep_wake.sql</c>). Only transitions are written, never live state. States are stored as lower-case names and
/// the actor as <see cref="Principal"/> text. History is kept; trimming it is a retention matter outside this store, unlike the
/// bounded session store.
/// </summary>
public sealed class PostgresSleepTransitionStore(NpgsqlDataSource dataSource) : ISleepTransitionStore
{
    private const int _maxCount = 1000;
    private const string _append =
        "INSERT INTO sleep_transition (at, service_id, version, from_state, to_state, trigger, actor, duration_ms) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)";
    private const string _recent =
        "SELECT at, service_id, version, from_state, to_state, trigger, actor, duration_ms FROM sleep_transition " +
        "WHERE service_id = $1 ORDER BY at DESC, id DESC LIMIT $2";

    /// <inheritdoc />
    public async ValueTask AppendAsync(SleepTransition transition, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transition);
        ArgumentException.ThrowIfNullOrWhiteSpace(transition.ServiceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(transition.Trigger);
        await using var cmd = dataSource.CreateCommand(_append);
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = Micros(transition.At) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = transition.ServiceId });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = transition.Version });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = transition.From.ToString().ToLowerInvariant() });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = transition.To.ToString().ToLowerInvariant() });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = transition.Trigger });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = transition.Actor.ToString() });
        cmd.Parameters.Add(new NpgsqlParameter<int?> { TypedValue = transition.DurationMs });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SleepTransition>> RecentAsync(string serviceId, int count, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceId);
        if (count <= 0)
        {
            return [];
        }

        await using var cmd = dataSource.CreateCommand(_recent);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = serviceId });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = Math.Min(count, _maxCount) });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<SleepTransition>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new SleepTransition(
                reader.GetFieldValue<DateTimeOffset>(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                Enum.Parse<SleepState>(reader.GetString(3), ignoreCase: true), Enum.Parse<SleepState>(reader.GetString(4), ignoreCase: true),
                reader.GetString(5), Principal.Parse(reader.GetString(6)), reader.IsDBNull(7) ? null : reader.GetInt32(7)));
        }

        return list;
    }

    private static DateTimeOffset Micros(DateTimeOffset value) => new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);
}
