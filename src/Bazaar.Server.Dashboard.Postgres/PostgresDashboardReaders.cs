using Bazaar.Server.Dashboard.AgentsKanban;
using Bazaar.Server.Dashboard.AwaitingYou;
using Npgsql;

namespace Bazaar.Server.Dashboard.Postgres;

/// <summary>
/// Counting helper for the dashboard readers. A table that does not exist (its module is not installed) gives null, so the dashboard
/// leaves that figure out instead of failing or showing a false zero.
/// </summary>
internal static class DashboardCounts
{
    internal const string UndefinedTable = "42P01";

    public static async Task<long?> CountAsync(NpgsqlDataSource dataSource, string sql, Action<NpgsqlParameterCollection>? parameters, CancellationToken ct)
    {
        try
        {
            await using var cmd = dataSource.CreateCommand(sql);
            parameters?.Invoke(cmd.Parameters);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (PostgresException e) when (e.SqlState == UndefinedTable)
        {
            return null;
        }
    }
}

/// <summary>Reads the "Awaiting you" figures from <c>approval</c>, <c>account_approval_decision</c>, <c>tasks</c> and <c>ward_stay</c>.</summary>
public sealed class PostgresAwaitingYouReader(NpgsqlDataSource dataSource, TimeProvider? time = null) : IAwaitingYouReader
{
    public async Task<AwaitingYouFigures> ReadAsync(CancellationToken ct)
    {
        var now = (time ?? TimeProvider.System).GetUtcNow();
        return new AwaitingYouFigures(
            PendingApprovals: await DashboardCounts.CountAsync(dataSource,
                "SELECT count(*) FROM approval WHERE status = 'pending' AND expires_at > $1",
                p => p.AddWithValue(now), ct).ConfigureAwait(false),
            AccountRequests: await DashboardCounts.CountAsync(dataSource,
                """
                SELECT count(*) FROM account_approval_decision d
                WHERE d.outcome = 'needs_owner'
                  AND d.decision_id = (SELECT max(d2.decision_id) FROM account_approval_decision d2 WHERE d2.request_id = d.request_id)
                """,
                null, ct).ConfigureAwait(false),
            CardsInReview: await DashboardCounts.CountAsync(dataSource,
                "SELECT count(*) FROM tasks WHERE state = 'review' AND gate = 'owner' AND review_approved_at IS NULL",
                null, ct).ConfigureAwait(false),
            WardStays: await DashboardCounts.CountAsync(dataSource,
                "SELECT count(*) FROM ward_stay WHERE discharged_at IS NULL",
                null, ct).ConfigureAwait(false));
    }
}

/// <summary>Reads the "Agents and Kanban" figures from <c>agent_activity</c>, <c>tasks</c> and <c>guard_event</c>.</summary>
public sealed class PostgresAgentsKanbanReader(NpgsqlDataSource dataSource) : IAgentsKanbanReader
{
    public async Task<AgentsKanbanFigures> ReadAsync(DateTimeOffset since, CancellationToken ct)
    {
        return new AgentsKanbanFigures(
            AgentsOnShift: await Count("SELECT count(*) FROM agent_activity WHERE availability IN ('on_shift', 'draining')", null, ct).ConfigureAwait(false),
            AgentsResting: await Count("SELECT count(*) FROM agent_activity WHERE availability IN ('break', 'off', 'vacation')", null, ct).ConfigureAwait(false),
            Ready: await Count("SELECT count(*) FROM tasks WHERE state = 'ready'", null, ct).ConfigureAwait(false),
            InProgress: await Count("SELECT count(*) FROM tasks WHERE state = 'in_progress'", null, ct).ConfigureAwait(false),
            Review: await Count("SELECT count(*) FROM tasks WHERE state = 'review'", null, ct).ConfigureAwait(false),
            DoneSince: await Count("SELECT count(*) FROM tasks WHERE state = 'done' AND updated_at >= $1", p => p.AddWithValue(since), ct).ConfigureAwait(false),
            GuardTripsSince: await Count("SELECT count(*) FROM guard_event WHERE created_at >= $1", p => p.AddWithValue(since), ct).ConfigureAwait(false));
    }

    private Task<long?> Count(string sql, Action<NpgsqlParameterCollection>? parameters, CancellationToken ct) =>
        DashboardCounts.CountAsync(dataSource, sql, parameters, ct);
}
