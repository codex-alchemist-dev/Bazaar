using Bazaar.Server.Dashboard.WorkLoop;
using Bazaar.Server.Gc.Create;
using Npgsql;

namespace Bazaar.Server.Dashboard.Postgres;

/// <summary>
/// Reads the "Work loop" figures (docs/design/02, Since-last-seen dashboard [PROPOSED]) from rows the loop modules already write:
/// <c>agent_activity</c> (presence), <c>inbox_item</c> (red-alert call-ins), <c>revive_resume</c> and <c>task_events</c> (revive and hand
/// back), <c>ryusei_trigger</c> and <c>ryusei_fire</c> (planning rounds) and <c>gc_event</c> in the agents' home GCs (handover notes). Reads
/// only; a table whose module is not installed gives a null figure.
/// </summary>
public sealed class PostgresWorkLoopReader(NpgsqlDataSource dataSource) : IWorkLoopReader
{
    /// <summary>The fixed purpose of the planning-round trigger (Bazaar.RyuseiFuda.PlanningRound <c>PlanningOptions.Purpose</c>, doc 38).
    /// Kept as a copy so this reader needs no reference to that module; the real-host test seeds with the module's constant.</summary>
    internal const string PlanningRoundPurpose = "Planning round. The planner looks at the active objectives that have no open card, breaks each into small cards with kanban.create_task and says in this GC what it made. Everyone else here waits for a card.";

    /// <summary>The inbox kind of a red-alert call-in wake (doc 09).</summary>
    internal const string CallInKind = "alert_callin";

    /// <summary>The client message key prefix of a handover note in the home GC (doc 09, Home GC and wrap-up turn).</summary>
    internal const string HandoverKeyPrefix = "handover:";

    /// <summary>The home GC of an agent: <c>DeterministicGcId("agent-home:&lt;agent id&gt;")</c> (doc 09).</summary>
    internal static Guid HomeGcId(Guid agentId) => GcCreationRules.DeterministicGcId("agent-home:" + agentId.ToString("D"));

    public async Task<WorkLoopFigures> ReadAsync(DateTimeOffset since, CancellationToken ct)
    {
        var homes = await HomeGcIdsAsync(ct).ConfigureAwait(false);
        return new WorkLoopFigures
        {
            OnShift = await Availability("on_shift", ct).ConfigureAwait(false),
            WrappingUp = await Availability("draining", ct).ConfigureAwait(false),
            OnBreak = await Availability("break", ct).ConfigureAwait(false),
            OffShift = await Availability("off", ct).ConfigureAwait(false),
            OnVacation = await Availability("vacation", ct).ConfigureAwait(false),
            CalledIn = await Count(
                "SELECT count(DISTINCT agent_id) FROM inbox_item WHERE kind = $1 AND state IN ('pending', 'claimed')",
                p => p.AddWithValue(CallInKind), ct).ConfigureAwait(false),
            StalledBeingRevived = await Count(
                """
                SELECT count(*) FROM tasks t
                WHERE t.state = 'in_progress'
                  AND EXISTS (SELECT 1 FROM revive_resume r WHERE r.task_id = t.id AND r.card_version = t.version)
                """,
                null, ct).ConfigureAwait(false),
            ResumeWakesSince = await Count("SELECT count(*) FROM revive_resume WHERE at >= $1", p => p.AddWithValue(since), ct).ConfigureAwait(false),
            HandedBackSince = await Count(
                """
                SELECT count(*) FROM task_events
                WHERE kind = 'task.transitioned' AND actor = 'system' AND at >= $1
                  AND COALESCE(from_state, payload->>'from') = 'in_progress' AND COALESCE(to_state, payload->>'to') = 'ready'
                """,
                p => p.AddWithValue(since), ct).ConfigureAwait(false),
            PlanningRoundsSince = await Count(
                """
                SELECT count(*) FROM ryusei_fire f JOIN ryusei_trigger t ON t.trigger_id = f.trigger_id
                WHERE t.purpose = $1 AND f.outcome = 'woke' AND f.at >= $2
                """,
                p => { p.AddWithValue(PlanningRoundPurpose); p.AddWithValue(since); }, ct).ConfigureAwait(false),
            LastPlanningRound = await Last(
                """
                SELECT max(f.at) FROM ryusei_fire f JOIN ryusei_trigger t ON t.trigger_id = f.trigger_id
                WHERE t.purpose = $1 AND f.outcome = 'woke'
                """,
                p => p.AddWithValue(PlanningRoundPurpose), ct).ConfigureAwait(false),
            HandoverNotesSince = homes is null ? null : await Count(
                "SELECT count(*) FROM gc_event WHERE gc_id = ANY($1) AND author_kind = 'system' AND starts_with(client_msg_id, $2) AND created_at >= $3",
                p => { p.AddWithValue(homes); p.AddWithValue(HandoverKeyPrefix); p.AddWithValue(since); }, ct).ConfigureAwait(false),
            LastHandoverNote = homes is null ? null : await Last(
                "SELECT max(created_at) FROM gc_event WHERE gc_id = ANY($1) AND author_kind = 'system' AND starts_with(client_msg_id, $2)",
                p => { p.AddWithValue(homes); p.AddWithValue(HandoverKeyPrefix); }, ct).ConfigureAwait(false),
        };
    }

    private async Task<Guid[]?> HomeGcIdsAsync(CancellationToken ct)
    {
        try
        {
            var homes = new List<Guid>();
            await using var cmd = dataSource.CreateCommand("SELECT agent_id FROM agent");
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                homes.Add(HomeGcId(reader.GetGuid(0)));
            }

            return [.. homes];
        }
        catch (PostgresException e) when (e.SqlState == DashboardCounts.UndefinedTable)
        {
            return null;
        }
    }

    private Task<long?> Availability(string availability, CancellationToken ct) =>
        Count("SELECT count(*) FROM agent_activity WHERE availability = $1", p => p.AddWithValue(availability), ct);

    private Task<long?> Count(string sql, Action<NpgsqlParameterCollection>? parameters, CancellationToken ct) =>
        DashboardCounts.CountAsync(dataSource, sql, parameters, ct);

    private async Task<WorkLoopLast?> Last(string sql, Action<NpgsqlParameterCollection> parameters, CancellationToken ct)
    {
        try
        {
            await using var cmd = dataSource.CreateCommand(sql);
            parameters(cmd.Parameters);
            return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) switch
            {
                DateTime at => new WorkLoopLast(new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc))),
                DateTimeOffset at => new WorkLoopLast(at),
                _ => new WorkLoopLast(null),
            };
        }
        catch (PostgresException e) when (e.SqlState == DashboardCounts.UndefinedTable)
        {
            return null;
        }
    }
}
