using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Watchdog.Postgres;

/// <summary>One stored boot (table <c>watchdog_boot</c>). <see cref="ReportJson"/> is the report document as jsonb canonical text.</summary>
public sealed record BootRecord(long BootId, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, bool Complete, string ReportJson);

/// <summary>
/// Stores boot reports (doc 75 section 5.10, <c>watchdog_boot</c>). A boot is begun with its first report and completed with the final
/// one, so a boot that never finished stays as a row with <c>complete = false</c>: the crash evidence. The report's own type needs the
/// Core boot hooks (doc 75 work package 1), which do not exist yet, so the document is opaque JSON here and nothing in it is
/// interpreted. Ids and versions only: a report never carries secrets or content.
/// </summary>
public sealed class PostgresWatchdogBootStore(NpgsqlDataSource dataSource)
{
    private const int _maxCount = 200;
    private const string _begin = "INSERT INTO watchdog_boot (started_at, report) VALUES ($1, $2) RETURNING boot_id";
    private const string _complete =
        "UPDATE watchdog_boot SET finished_at = $2, complete = true, report = $3 WHERE boot_id = $1 AND complete = false";
    private const string _recent =
        "SELECT boot_id, started_at, finished_at, complete, report::text FROM watchdog_boot ORDER BY boot_id DESC LIMIT $1";

    /// <summary>Records the start of a boot and returns its id.</summary>
    /// <exception cref="ArgumentException">The report is not a JSON document.</exception>
    public async Task<long> BeginAsync(DateTimeOffset startedAt, string reportJson, CancellationToken ct)
    {
        RequireJson(reportJson);
        await using var cmd = dataSource.CreateCommand(_begin);
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = PostgresWatchdogEventSink.Micros(startedAt) });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = reportJson });
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Marks a boot complete with its final report. False when the boot is unknown or already complete (a boot is completed once).
    /// </summary>
    /// <exception cref="ArgumentException">The report is not a JSON document.</exception>
    public async Task<bool> CompleteAsync(long bootId, DateTimeOffset finishedAt, string reportJson, CancellationToken ct)
    {
        RequireJson(reportJson);
        await using var cmd = dataSource.CreateCommand(_complete);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = bootId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = PostgresWatchdogEventSink.Micros(finishedAt) });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = reportJson });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <summary>The most recent boots, newest first. <paramref name="count"/> is clamped to 1 through 200.</summary>
    public async Task<IReadOnlyList<BootRecord>> RecentAsync(int count, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_recent);
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = Math.Clamp(count, 1, _maxCount) });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<BootRecord>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new BootRecord(
                reader.GetInt64(0), reader.GetFieldValue<DateTimeOffset>(1), reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetBoolean(3), reader.GetString(4)));
        }

        return list;
    }

    private static void RequireJson(string reportJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportJson);
        try
        {
            using var _ = JsonDocument.Parse(reportJson);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("A boot report must be a JSON document.", nameof(reportJson), ex);
        }
    }
}
