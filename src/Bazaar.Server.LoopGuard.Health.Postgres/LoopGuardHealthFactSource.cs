using Bazaar.Server.Health;
using Npgsql;

namespace Bazaar.Server.LoopGuard.Health.Postgres;

/// <summary>
/// The loop guard's contribution to project health (doc 25 morale signal <c>loop_guard_trips</c>, PROPOSED). The health project id is
/// the GC's <c>project</c> metadata slug (doc 01 GC metadata), the same attribution the Council uses: a trip belongs to the project of the
/// GC it tripped in. A trip with no GC (a RyuseiFuda trigger trip) feeds nothing. The agent that tripped is never read, so the signal
/// cannot become a per-agent score. A host with no data source feeds nothing.
/// </summary>
public sealed class LoopGuardHealthFactSource(NpgsqlDataSource? dataSource) : IHealthFactSource
{
    private const string _tripsSql = """
        SELECT e.id, e.created_at
        FROM guard_event e
        JOIN gc g ON g.gc_id = e.gc_id
        WHERE g.metadata ->> 'project' = @project
          AND e.created_at >= @from AND e.created_at < @to
        ORDER BY e.created_at, e.id
        """;

    public async Task<HealthFacts> ReadAsync(string projectId, DateOnly day, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        if (dataSource is null)
            return HealthFacts.Empty;

        var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        await using var cmd = dataSource.CreateCommand(_tripsSql);
        cmd.Parameters.AddWithValue("project", projectId);
        cmd.Parameters.AddWithValue("from", start);
        cmd.Parameters.AddWithValue("to", start.AddDays(1));

        var trips = new List<GuardTripFact>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            trips.Add(new GuardTripFact(reader.GetGuid(0).ToString("D"), reader.GetFieldValue<DateTimeOffset>(1)));

        return new HealthFacts { GuardTrips = trips };
    }
}

/// <summary>Every project slug that has a loop-guard trip in one of its GCs is a health project.</summary>
public sealed class LoopGuardHealthProjectSource(NpgsqlDataSource? dataSource) : IHealthProjectSource
{
    private const string _projectsSql = """
        SELECT DISTINCT g.metadata ->> 'project'
        FROM guard_event e
        JOIN gc g ON g.gc_id = e.gc_id
        WHERE btrim(coalesce(g.metadata ->> 'project', '')) <> ''
        ORDER BY 1
        """;

    public async Task<IReadOnlyList<string>> ListProjectsAsync(CancellationToken cancellationToken = default)
    {
        if (dataSource is null)
            return [];

        await using var cmd = dataSource.CreateCommand(_projectsSql);
        var projects = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            projects.Add(reader.GetString(0));
        return projects;
    }
}
