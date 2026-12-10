using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Tests.Agents.Data;
using Bazaar.Testing.Postgres;
using static Bazaar.Server.Tests.Agents.Turns.ScriptedModelGateway;

namespace Bazaar.Server.Tests.Agents.Turns;

/// <summary>
/// The agent's token quota in the turn loop (doc 48 section 11, doc 06 "Quota and spend limits still apply"): checked before every new step, booked
/// after every model call that was actually made. Against PostgreSQL, with a fake quota.
/// </summary>
public sealed class TurnTokenBudgetTests(AgentDb db) : IClassFixture<AgentDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AgentRepository Agents => new(db.DataSource);

    private InboxRepository Inbox => new(db.DataSource);

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private async Task<(Guid Agent, Guid Item)> AgentWithItemAsync()
    {
        var agent = await Agents.CreateAsync("budget", null, Ct);
        await Inbox.EnqueueAsync(new InboxEnqueue(agent, "mention", 1, SourceRef: $"dm-{Guid.NewGuid():N}"), Ct);
        var item = (await PgTurnRunner.PendingItemsAsync(db.DataSource, agent, Ct)).Single();
        return (agent, item);
    }

    private static ModelEvent[] ToolCall(string name) =>
    [
        new ModelEvent.ToolCallStart("c1", name),
        new ModelEvent.ToolCallArgsDelta("c1", "{}"),
        new ModelEvent.ToolCallEnd("c1"),
        UsageEvent(10, 5),
        DoneEvent(StopReason.ToolUse),
    ];

    [Fact]
    public async Task A_turn_whose_quota_is_used_up_makes_no_model_call_and_keeps_its_inbox_item()
    {
        SkipWithoutDatabase();
        var (agent, item) = await AgentWithItemAsync();
        var gateway = new ScriptedModelGateway();
        var budget = new FakeBudget(limit: 0);
        var runner = PgTurnRunner.Create(db.DataSource, gateway, new RecordingToolDispatcher(), budget: budget);

        var result = await runner.RunAsync(PgTurnRunner.Request(agent, [item]), Ct);

        Assert.Equal(TurnEndReason.TokenBudget, result.Reason);
        Assert.Equal(0, gateway.Calls);
        Assert.Equal([item], await PgTurnRunner.PendingItemsAsync(db.DataSource, agent, Ct));
    }

    [Fact]
    public async Task A_model_call_that_fills_the_quota_is_booked_and_the_turn_stops_before_its_tool_and_its_next_call()
    {
        SkipWithoutDatabase();
        var (agent, item) = await AgentWithItemAsync();
        var gateway = new ScriptedModelGateway().Reply(ToolCall("lookup"));
        var dispatcher = new RecordingToolDispatcher();
        var budget = new FakeBudget(limit: 15);
        var runner = PgTurnRunner.Create(db.DataSource, gateway, dispatcher, budget: budget);

        var result = await runner.RunAsync(PgTurnRunner.Request(agent, [item]), Ct);

        Assert.Equal(TurnEndReason.TokenBudget, result.Reason);
        Assert.Equal(1, gateway.Calls);
        Assert.Empty(dispatcher.Requests);
        Assert.Equal(15, budget.Used);
        Assert.Equal([item], await PgTurnRunner.PendingItemsAsync(db.DataSource, agent, Ct));
    }

    [Fact]
    public async Task A_final_answer_that_overshoots_the_quota_is_delivered_and_booked_in_full()
    {
        SkipWithoutDatabase();
        var (agent, item) = await AgentWithItemAsync();
        var gateway = new ScriptedModelGateway().Reply(FinalAnswer("All done."));
        var budget = new FakeBudget(limit: 1);
        var runner = PgTurnRunner.Create(db.DataSource, gateway, new RecordingToolDispatcher(), budget: budget);

        var result = await runner.RunAsync(PgTurnRunner.Request(agent, [item]), Ct);

        Assert.Equal(TurnEndReason.FinalMessage, result.Reason);
        Assert.Equal(15, budget.Used);
        // The next turn is denied at its first check: the overshoot is one call, not a hole.
        Assert.False((await budget.CheckAsync(agent, Ct)).Allowed);
    }

    [Fact]
    public async Task A_quota_that_cannot_be_read_stops_the_turn_before_any_model_call()
    {
        SkipWithoutDatabase();
        var (agent, item) = await AgentWithItemAsync();
        var gateway = new ScriptedModelGateway();
        var runner = PgTurnRunner.Create(db.DataSource, gateway, new RecordingToolDispatcher(), budget: new FakeBudget(limit: 100) { Fault = true });

        var result = await runner.RunAsync(PgTurnRunner.Request(agent, [item]), Ct);

        Assert.Equal(TurnEndReason.TokenBudget, result.Reason);
        Assert.Equal(0, gateway.Calls);
    }

    [Fact]
    public async Task A_failure_to_book_the_spend_does_not_fail_the_turn()
    {
        SkipWithoutDatabase();
        var (agent, item) = await AgentWithItemAsync();
        var gateway = new ScriptedModelGateway().Reply(FinalAnswer("Hello."));
        var runner = PgTurnRunner.Create(db.DataSource, gateway, new RecordingToolDispatcher(), budget: new FakeBudget(limit: 1000) { RecordFault = true });

        var result = await runner.RunAsync(PgTurnRunner.Request(agent, [item]), Ct);

        Assert.Equal(TurnEndReason.FinalMessage, result.Reason);
    }

    private sealed class FakeBudget(long limit) : ITurnTokenBudget
    {
        public long Used { get; private set; }

        public bool Fault { get; init; }

        public bool RecordFault { get; init; }

        public Task<TurnBudgetDecision> CheckAsync(Guid agentId, CancellationToken cancellationToken)
        {
            if (Fault)
                throw new InvalidOperationException("store down");
            return Task.FromResult(Used < limit ? TurnBudgetDecision.Allow : TurnBudgetDecision.Deny("the hour token quota is used up"));
        }

        public Task RecordAsync(Guid agentId, long tokens, CancellationToken cancellationToken)
        {
            if (RecordFault)
                throw new InvalidOperationException("store down");
            Used += tokens;
            return Task.CompletedTask;
        }
    }
}
