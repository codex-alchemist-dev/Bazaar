using Bazaar.Server.Health;
using Npgsql;

namespace Bazaar.Server.WorkLoop.Health.Postgres;

/// <summary>
/// The work loop's contribution to project health (doc 25, PROPOSED). The health project id is the project slug (doc 93). Everything is
/// read-only SELECT on <c>tasks</c>, <c>task_events</c>, <c>project</c> and <c>ward_stay</c>, and no sample ever names an agent: a ward
/// stay is attributed to a project, and only as a count, under <see cref="WardAttribution"/>. A host without one of the tables feeds nothing
/// for that part.
/// </summary>
public sealed class WorkLoopHealthFactSource(NpgsqlDataSource? dataSource, WardAttribution attribution = WardAttribution.None) : IHealthFactSource
{
    private const string _doneSql = """
        SELECT t.id, e.at,
               (SELECT min(s.at) FROM task_events s
                 WHERE s.task_id = t.id AND s.kind = 'task.transitioned'
                   AND COALESCE(s.to_state, s.payload ->> 'to') = 'in_progress' AND s.at <= e.at)
        FROM task_events e
        JOIN tasks t ON t.id = e.task_id
        JOIN project p ON p.id = t.project_id
        WHERE p.slug = @project AND e.kind = 'task.transitioned'
          AND COALESCE(e.to_state, e.payload ->> 'to') = 'done'
          AND e.at >= @from AND e.at < @to
        ORDER BY e.at, e.seq
        """;

    private const string _stalledSql = """
        SELECT t.id, e.at
        FROM task_events e
        JOIN tasks t ON t.id = e.task_id
        JOIN project p ON p.id = t.project_id
        WHERE p.slug = @project AND e.kind = 'task.transitioned' AND e.actor = 'system'
          AND COALESCE(e.from_state, e.payload ->> 'from') = 'in_progress'
          AND COALESCE(e.to_state, e.payload ->> 'to') = 'ready'
          AND e.at >= @from AND e.at < @to
        ORDER BY e.at, e.seq
        """;

    // A stay counts for the project when its agent owned a card there that existed at admission and had not moved to Done by then.
    private const string _wardSql = """
        SELECT s.id, s.admitted_at, s.trigger
        FROM ward_stay s
        WHERE s.admitted_at >= @from AND s.admitted_at < @to
          AND EXISTS (
            SELECT 1 FROM tasks t JOIN project p ON p.id = t.project_id
            WHERE p.slug = @project AND t.owner_agent_id = s.agent_id AND t.created_at <= s.admitted_at
              AND NOT EXISTS (
                SELECT 1 FROM task_events d
                WHERE d.task_id = t.id AND d.kind = 'task.transitioned'
                  AND COALESCE(d.to_state, d.payload ->> 'to') = 'done' AND d.at <= s.admitted_at))
        ORDER BY s.admitted_at, s.id
        """;

    public async Task<HealthFacts> ReadAsync(string projectId, DateOnly day, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        if (dataSource is null)
            return HealthFacts.Empty;

        var from = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var to = from.AddDays(1);

        var done = new List<CardDoneFact>();
        await using (var cmd = Command(_doneSql, projectId, from, to))
        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var at = reader.GetFieldValue<DateTimeOffset>(1);
                double? hours = reader.IsDBNull(2) ? null : (at - reader.GetFieldValue<DateTimeOffset>(2)).TotalHours;
                done.Add(new CardDoneFact(reader.GetGuid(0).ToString("D"), at, hours));
            }
        }

        var stalled = new List<StalledCardFact>();
        await using (var cmd = Command(_stalledSql, projectId, from, to))
        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                stalled.Add(new StalledCardFact(reader.GetGuid(0).ToString("D"), reader.GetFieldValue<DateTimeOffset>(1)));
        }

        var admissions = new List<WardAdmissionFact>();
        var quota = new List<QuotaStopFact>();
        if (attribution == WardAttribution.OpenCards)
        {
            await using var cmd = Command(_wardSql, projectId, from, to);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var id = reader.GetGuid(0).ToString("D");
                var at = reader.GetFieldValue<DateTimeOffset>(1);
                admissions.Add(new WardAdmissionFact(id, at));
                if (reader.GetString(2) == "token_hard_stop")
                    quota.Add(new QuotaStopFact(id, at));
            }
        }

        return new HealthFacts { CardsDone = done, StalledCards = stalled, WardAdmissions = admissions, QuotaStops = quota };
    }

    private NpgsqlCommand Command(string sql, string projectId, DateTimeOffset from, DateTimeOffset to)
    {
        var cmd = dataSource!.CreateCommand(sql);
        cmd.Parameters.AddWithValue("project", projectId);
        cmd.Parameters.AddWithValue("from", from);
        cmd.Parameters.AddWithValue("to", to);
        return cmd;
    }
}

/// <summary>Every project slug that has a card is a health project for the work-loop readings.</summary>
public sealed class WorkLoopHealthProjectSource(NpgsqlDataSource? dataSource) : IHealthProjectSource
{
    private const string _projectsSql = """
        SELECT DISTINCT p.slug FROM tasks t JOIN project p ON p.id = t.project_id ORDER BY 1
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
