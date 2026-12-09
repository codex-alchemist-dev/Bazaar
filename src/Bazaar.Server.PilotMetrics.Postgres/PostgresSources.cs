using Bazaar.Server.Coding.Checks;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.PilotMetrics.Postgres;

/// <summary>Shared helpers for the read-only pilot queries.</summary>
internal static class PilotSql
{
    /// <summary>Postgres SQLSTATE for a table that does not exist: the owning module's migration has not run here.</summary>
    private const string _undefinedTable = "42P01";

    public static async ValueTask<MetricReading<T>> ReadAsync<T>(
        NpgsqlDataSource dataSource,
        string sql,
        string missingTableReason,
        DateTimeOffset from,
        DateTimeOffset until,
        Func<NpgsqlDataReader, T> map,
        CancellationToken ct)
    {
        try
        {
            await using var cmd = dataSource.CreateCommand(sql);
            cmd.Parameters.Add(new NpgsqlParameter<DateTime>("from", NpgsqlDbType.TimestampTz) { TypedValue = from.UtcDateTime });
            cmd.Parameters.Add(new NpgsqlParameter<DateTime>("until", NpgsqlDbType.TimestampTz) { TypedValue = until.UtcDateTime });
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await reader.ReadAsync(ct).ConfigureAwait(false);
            return MetricReading.Available(map(reader));
        }
        catch (PostgresException e) when (e.SqlState == _undefinedTable)
        {
            return MetricReading.Unavailable<T>(missingTableReason);
        }
    }
}

/// <summary>
/// Loop-guard trips from <c>guard_event</c> (doc 06, Loop guards). Only trips that belong to a GC count, so the rate per thread is
/// like for like; a trip with no GC (a RyuseiFuda trigger trip) has no thread.
/// </summary>
public sealed class PostgresGuardTripSource(NpgsqlDataSource dataSource) : IGuardTripSource
{
    private const string _sql = "SELECT count(*) FROM guard_event WHERE gc_id IS NOT NULL AND created_at >= @from AND created_at < @until";

    /// <inheritdoc />
    public ValueTask<MetricReading<GuardTripFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct) =>
        PilotSql.ReadAsync(dataSource, _sql, "The guard_event table does not exist.", fromUtc, untilUtc, r => new GuardTripFacts(r.GetInt64(0)), ct);
}

/// <summary>
/// Threads from <c>gc_event</c>: distinct GCs with at least one event written by an owner, human or agent in the window. System events
/// alone do not make a thread, because a quiet GC that only the platform wrote to is not a conversation the loop guards watch.
/// </summary>
public sealed class PostgresThreadActivitySource(NpgsqlDataSource dataSource) : IThreadActivitySource
{
    private const string _sql = """
        SELECT count(DISTINCT gc_id) FROM gc_event
        WHERE author_kind IN ('owner', 'human', 'agent') AND created_at >= @from AND created_at < @until
        """;

    /// <inheritdoc />
    public ValueTask<MetricReading<ThreadFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct) =>
        PilotSql.ReadAsync(dataSource, _sql, "The gc_event table does not exist.", fromUtc, untilUtc, r => new ThreadFacts(r.GetInt64(0)), ct);
}

/// <summary>
/// Outcomes from the outcome ledger: distinct PRs the owner accepted (<c>outcome_event.kind = 'owner_accept'</c>) in the window.
/// A merged PR has no persisted merge fact of its own today, so it is not counted separately; an accepted PR is the outcome.
/// </summary>
public sealed class PostgresOwnerAcceptOutcomeSource(NpgsqlDataSource dataSource) : IOutcomeSource
{
    private const string _sql = """
        SELECT count(DISTINCT pr_ref) FROM outcome_event
        WHERE kind = 'owner_accept' AND occurred_at >= @from AND occurred_at < @until
        """;

    /// <inheritdoc />
    public ValueTask<MetricReading<OutcomeFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct) =>
        PilotSql.ReadAsync(dataSource, _sql, "The outcome_event table does not exist.", fromUtc, untilUtc, r => new OutcomeFacts(r.GetInt64(0)), ct);
}

/// <summary>
/// Fake-success results from <c>check_runs.flags</c> (doc 17, Verification step 4): runs in the window, and those flagged with a skip or
/// <c>#if false</c> added or a test or assertion removed.
/// </summary>
public sealed class PostgresFakeSuccessSource(NpgsqlDataSource dataSource) : IFakeSuccessSource
{
    private static readonly string _sql = $"""
        SELECT count(*), count(*) FILTER (WHERE flags && ARRAY['{FlagCodes.SkipAdded}', '{FlagCodes.IfFalseAdded}', '{FlagCodes.TestRemoved}', '{FlagCodes.AssertionRemoved}']::text[])
        FROM check_runs WHERE ran_at >= @from AND ran_at < @until
        """;

    /// <inheritdoc />
    public ValueTask<MetricReading<FakeSuccessFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct) =>
        PilotSql.ReadAsync(dataSource, _sql, "The check_runs table does not exist (the coding store is not installed).", fromUtc, untilUtc, r => new FakeSuccessFacts(r.GetInt64(0), r.GetInt64(1)), ct);
}
