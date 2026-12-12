using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// One running Bazaar with tight loop-guard limits, for the guards the wake loop and the turn runner feed (docs/design/06 "Loop guards"):
/// mention depth 2, an identical tool call at most twice in a row and three wakes an hour. The ping-pong limit is out of the way, so only
/// the guard under test can trip. <c>loop-a</c> and <c>loop-b</c> share one group chat and can mention each other.
/// </summary>
public sealed class LoopGuardGapsFixture : EndToEndFixture
{
    /// <summary>Wakes per agent per hour before the wake guard trips.</summary>
    public const int WakesPerHour = 3;

    protected override IEnumerable<string> ExtraKeys() =>
    [
        "--Bazaar:Runtime:Guard:MentionDepth=2",
        "--Bazaar:Runtime:Guard:RepeatToolCall=2",
        $"--Bazaar:Runtime:Guard:WakesPerHour={WakesPerHour}",
        "--Bazaar:Runtime:Guard:ScoredWakesPerHour=1",
        "--Bazaar:Runtime:Guard:PingPongLimit=50",
    ];

    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var a = LaneOf("loop-a");
        var b = LaneOf("loop-b");
        var tool = LaneOf("loop-tool");
        var poll = LaneOf("loop-poll");
        await using var batch = db.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0)")
        {
            Parameters = { new() { Value = a.GcId }, new() { Value = b.AgentId } },
        });
        foreach (var (agent, handle) in new[] { (a.AgentId, "loopa"), (b.AgentId, "loopb") })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(
                "INSERT INTO principal_handle (principal_id, principal_kind, handle) VALUES ($1, 'agent', $2) ON CONFLICT (principal_id) DO UPDATE SET handle = EXCLUDED.handle")
            {
                Parameters = { new() { Value = agent }, new() { Value = handle } },
            });
        }

        foreach (var granted in new[] { tool, poll })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'kanban.transition', 'e2e-harness') ON CONFLICT DO NOTHING")
            {
                Parameters = { new() { Value = granted.AgentId } },
            });
        }

        await batch.ExecuteNonQueryAsync(ct);
    }
}
