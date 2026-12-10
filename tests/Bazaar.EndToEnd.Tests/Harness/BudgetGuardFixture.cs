using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// One running Bazaar with a small token quota and a short ping-pong limit, for the spend-cap and loop-guard tests (docs/design/06 "Loop
/// guards and scheduling", docs/design/48 section 11). The stub model reports 19 tokens for every call, so an hourly limit of 30 admits two calls
/// for one agent and not a third. Two lanes, <c>guard-a</c> and <c>guard-b</c>, share one group chat and can mention each other.
/// </summary>
public sealed class BudgetGuardFixture : EndToEndFixture
{
    /// <summary>Tokens per agent per hour. The stub reports 19 per model call (12 in, 7 out).</summary>
    public const int HourlyTokens = 30;

    /// <summary>Alternating agent messages allowed before the ping-pong guard trips.</summary>
    public const int PingPongLimit = 3;

    /// <summary>Tokens the stub model reports for every call.</summary>
    public const int TokensPerCall = 19;

    /// <summary>The group chat the two guard agents share (the lane GC of <c>guard-a</c>).</summary>
    public static Guid GuardGc => LaneOf("guard-a").GcId;

    protected override IEnumerable<string> ExtraKeys() =>
    [
        $"--Bazaar:Safety:Budgets:HourlyTokens={HourlyTokens}",
        $"--Bazaar:Runtime:Guard:PingPongLimit={PingPongLimit}",
    ];

    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var a = LaneOf("guard-a");
        var b = LaneOf("guard-b");
        await using var batch = db.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0)")
        {
            Parameters = { new() { Value = a.GcId }, new() { Value = b.AgentId } },
        });
        foreach (var (agent, handle) in new[] { (a.AgentId, "guarda"), (b.AgentId, "guardb") })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(
                "INSERT INTO principal_handle (principal_id, principal_kind, handle) VALUES ($1, 'agent', $2) ON CONFLICT (principal_id) DO UPDATE SET handle = EXCLUDED.handle")
            {
                Parameters = { new() { Value = agent }, new() { Value = handle } },
            });
        }

        await batch.ExecuteNonQueryAsync(ct);
    }
}
