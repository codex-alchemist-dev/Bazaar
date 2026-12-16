using System.Globalization;
using System.Text;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// The standing planning round (docs/design/38, "Planning round" [PROPOSED]). The board is empty and a roadmap objective is active. Nobody sends a
/// message: the host's planning pass makes one interval trigger for the planner, the first tick fires it, the fire opens a new GC with the planner and
/// the engineer in it, the planner's turn calls <c>kanban.create_task</c> there, dispatch offers the unassigned Ready card to the engineer, and the
/// engineer claims it.
/// </summary>
public sealed class PlanningRoundTests(PlanningRoundFixture env) : PlanningRoundChecks(env), IClassFixture<PlanningRoundFixture>
{
    [Fact]
    public Task One_planning_fire_opens_a_gc_and_yields_a_card_that_another_agent_claims() => RunAsync();
}

/// <summary>
/// The first objective written by setup (docs/design/38, "First objective on install" [PROPOSED]): the same round as above, but the roadmap rows come from the
/// real setup step, real git and the real Vault indexer instead of a hand-made insert. It also asserts the GC messages the round leaves, as the owner
/// rule (GCs are visual) asks.
/// </summary>
public sealed class FirstObjectivePlanningTests(FirstObjectiveFixture env) : PlanningRoundChecks(env), IClassFixture<FirstObjectiveFixture>
{
    [Fact]
    public async Task A_fresh_company_with_a_setup_written_objective_gets_a_planning_gc_and_a_card_linked_to_it()
    {
        await RunAsync();
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal("objective", await ScalarAsync("SELECT frontmatter->>'kind' FROM vault_docs WHERE vault_id = $1 AND path = $2", [EndToEndFixture.IntakeVaultId, PlanningRoundFixture.Objective], ct));
        Assert.Equal(PlanningRoundFixture.Objective, await ScalarAsync("SELECT l.ref FROM task_links l JOIN tasks t ON t.id = l.task_id WHERE t.project_id = $1 AND l.kind = 'vault_doc'", [EndToEndFixture.IntakeProjectId], ct));
    }
}

public abstract class PlanningRoundChecks(PlanningRoundFixture env)
{
    protected async Task RunAsync()
    {
        env.RequireRunning();
        var planner = EndToEndFixture.LaneOf("planning-a");
        var worker = EndToEndFixture.LaneOf("planning-b");
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal("0", await ScalarAsync("SELECT count(*)::text FROM tasks WHERE project_id = $1", EndToEndFixture.IntakeProjectId, ct));

        // The proposer's objective list reaches every agent's context, but only the planner is offered the tool, so the call is keyed on the tool list in the request body.
        env.Model.QueueToolCallWhenRequestContains(
            "kanban.create_task",
            $$"""{"title":"Write the release notes","objective":"{{PlanningRoundFixture.Objective}}"}""",
            "\"function\":{\"name\":\"kanban.create_task\"");

        var cts = new { Token = ct };

        // The pass creates the trigger, the tick (every minute) fires it.
        string? triggerId = null;
        for (var i = 0; i < 100 && triggerId is null; i++)
        {
            await Task.Delay(500, cts.Token);
            triggerId = await ScalarAsync("SELECT trigger_id::text FROM ryusei_trigger WHERE $1 = ANY (target_agent_ids) AND ping_mode = 'new_gc'", planner.AgentId, cts.Token);
        }

        Assert.True(triggerId is not null, await DiagnosticsAsync("The planning pass never made the trigger.", cts.Token));
        Assert.Equal("active", await ScalarAsync("SELECT state FROM ryusei_trigger WHERE trigger_id = $1::uuid", triggerId, cts.Token));

        Guid cardId = default;
        for (var i = 0; i < 150 && cardId == default; i++)
        {
            await Task.Delay(1000, cts.Token);
            if (await ScalarAsync("SELECT id::text FROM tasks WHERE project_id = $1", EndToEndFixture.IntakeProjectId, cts.Token) is { } id)
            {
                cardId = Guid.Parse(id);
            }
        }

        Assert.True(cardId != default, await DiagnosticsAsync("The planning round never produced a card.", cts.Token));

        // The card was made in the GC the fire opened, by the planner, and that GC holds both agents.
        var originGc = Guid.Parse((await ScalarAsync("SELECT origin_gc_id::text FROM tasks WHERE id = $1", cardId, cts.Token))!);
        Assert.NotEqual(planner.GcId, originGc);
        Assert.Equal("agent:" + planner.AgentId.ToString("D"), await ScalarAsync("SELECT actor FROM task_events WHERE task_id = $1 AND kind = 'task.created'", cardId, cts.Token));
        Assert.Equal("2", await ScalarAsync("SELECT count(*)::text FROM gc_member WHERE gc_id = $1 AND principal_id IN ($2, $3) AND left_seq IS NULL", originGc, planner.AgentId, worker.AgentId, cts.Token));

        // GCs are visual (owner rule 2026-12-12): the round leaves its words in the GC the fire opened, not only a card.
        string? said = null;
        for (var i = 0; i < 60 && said is null; i++)
        {
            said = await ScalarAsync("SELECT 'yes' FROM gc_message WHERE gc_id = $1 AND author_id = $2 LIMIT 1", [originGc, planner.AgentId], cts.Token);
            if (said is null) await Task.Delay(500, cts.Token);
        }

        Assert.True(said is not null, await DiagnosticsAsync("The planner left no message in the planning GC.", cts.Token));

        // The planner's turn showed the trigger's purpose, marked untrusted (doc 38, "Purpose in the woken turn's context").
        Assert.Contains(env.Model.Requests, r => r.Body.Contains("trigger purpose (untrusted agent-written text)", StringComparison.Ordinal) && r.Body.Contains("Planning round.", StringComparison.Ordinal));

        // Only the planner was pinged: the engineer is a member of the GC but has no ping item (dispatch wakes it with the assignment below).
        Assert.Equal("1", await ScalarAsync("SELECT count(*)::text FROM inbox_item WHERE kind = 'ryusei_ping'", [], ct));
        Assert.Equal(planner.AgentId.ToString("D"), await ScalarAsync("SELECT agent_id::text FROM inbox_item WHERE kind = 'ryusei_ping'", [], ct));

        // Dispatch offers the unassigned Ready card to the engineer; its claim, queued by card id, as in IntakeTests (Ready is version 2, the offer makes 3).
        env.Model.QueueToolCall("kanban.transition", $$"""{"taskId":"{{cardId:D}}","to":"in_progress","expectedVersion":3,"reason":"Taking the release notes."}""", cardId.ToString("D"));
        string? seen = null;
        for (var i = 0; i < 120 && seen != "in_progress"; i++)
        {
            await Task.Delay(500, cts.Token);
            seen = await ScalarAsync("SELECT state FROM tasks WHERE id = $1", cardId, cts.Token);
        }

        Assert.True(seen == "in_progress", await DiagnosticsAsync("The engineer never claimed the card.", cts.Token));
        Assert.Equal(worker.AgentId.ToString("D"), await ScalarAsync("SELECT owner_agent_id::text FROM tasks WHERE id = $1", cardId, cts.Token));

        // The assignment wake tells the engineer the card's version and to claim first (a real model guessed expectedVersion 1 without it; docs/design/12, "What the assignment wake shows").
        Assert.Contains(env.Model.Requests, r => r.Body.Contains("Claim it first: kanban.transition with to=in_progress and expectedVersion=3", StringComparison.Ordinal) && r.Body.Contains("version 3", StringComparison.Ordinal));

        // One trigger only: the pass did not make a second one.
        Assert.Equal("1", await ScalarAsync("SELECT count(*)::text FROM ryusei_trigger WHERE $1 = ANY (target_agent_ids)", planner.AgentId, cts.Token));
    }

    protected async Task<string?> ScalarAsync(string sql, object arg, CancellationToken ct) => await ScalarAsync(sql, [arg], ct);

    private async Task<string?> ScalarAsync(string sql, object arg, object arg2, object arg3, CancellationToken ct) => await ScalarAsync(sql, [arg, arg2, arg3], ct);

    protected async Task<string?> ScalarAsync(string sql, object[] args, CancellationToken ct)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        foreach (var a in args)
        {
            cmd.Parameters.AddWithValue(a);
        }

        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    private async Task<string> DiagnosticsAsync(string headline, CancellationToken ct)
    {
        var sb = new StringBuilder(headline).AppendLine();
        foreach (var sql in new[]
        {
            "SELECT 'trigger ' || state || ' ' || ping_mode || ' fires=' || fire_count || ' next=' || coalesce(next_fire_at::text, '-') FROM ryusei_trigger",
            "SELECT 'inbox ' || kind || ' ' || state || ' ' || agent_id FROM inbox_item",
            "SELECT 'task ' || state || ' v' || version FROM tasks",
            "SELECT 'turn ' || status || ' ' || wake_reason FROM turn",
            "SELECT 'step ' || n || ' ' || kind || ' ' || status || ' ' || left(coalesce(response::text, ''), 300) FROM turn_step ORDER BY started_at",
        })
        {
            try
            {
                await using var cmd = env.Db.CreateCommand(sql);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    sb.AppendLine(reader.GetString(0));
                }
            }
            catch (Npgsql.PostgresException ex)
            {
                sb.AppendLine("diagnostic query failed: " + ex.MessageText);
            }
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"model calls: {env.Model.Requests.Count}");
        foreach (var r in env.Model.Requests)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"request tools: {string.Join(",", System.Text.RegularExpressions.Regex.Matches(r.Body, "\"function\":\\{\"name\":\"([^\"]+)\"").Select(m => m.Groups[1].Value))}");
        }

        foreach (var line in env.Host.Log.Split('\n').Where(l => !l.StartsWith("info", StringComparison.Ordinal) && !l.Contains("   at ", StringComparison.Ordinal)).TakeLast(40))
        {
            sb.AppendLine(line);
        }

        return sb.ToString();
    }
}
