using System.Text.Json;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Agents.Recovery;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Tests.Agents.Data;
using Bazaar.Server.Tests.Agents.Turns.Runner;
using Bazaar.Testing.Postgres;
using static Bazaar.Server.Tests.Agents.Turns.ScriptedModelGateway;

namespace Bazaar.Server.Tests.Agents.Turns;

/// <summary>
/// Turn-loop behaviour the runner tests under <c>Runner/</c> do not cover: a continued answer, cross-turn reuse after a crash,
/// reply targets for wakes with no trigger GC, and the option checks. Against PostgreSQL.
/// </summary>
public sealed class TurnRunnerTests(AgentDb db) : IClassFixture<AgentDb>
{
    private static readonly TimeSpan _lease = TimeSpan.FromMinutes(5);

    private AgentRepository Agents => new(db.DataSource);

    private TurnRepository Turns => new(db.DataSource);

    private TurnStepRepository Steps => new(db.DataSource);

    private LeaseRepository Leases => new(db.DataSource);

    private InboxRepository Inbox => new(db.DataSource);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private TurnRunner Runner(ScriptedModelGateway gateway, TurnRunnerOptions? options = null, FakePostSink? posts = null) =>
        PgTurnRunner.Create(db.DataSource, gateway, new RecordingToolDispatcher(), options, posts: posts);

    /// <summary>An agent with <paramref name="items"/> pending mention items.</summary>
    private async Task<Guid> AgentWithItemsAsync(int items)
    {
        var agent = await Agents.CreateAsync("runner", null, Ct);
        for (var i = 0; i < items; i++)
            await Inbox.EnqueueAsync(new InboxEnqueue(agent, "mention", 1, SourceRef: $"dm-{Guid.NewGuid():N}"), Ct);
        return agent;
    }

    private static string ModelStepJson(string text, StopReason stop) =>
        JsonSerializer.Serialize(
            new ModelStepPayload(text, [], new GatewayTokenUsage(10, 0, 0, 0, 5, 0), stop, "fake-model"),
            TurnRunnerJson.Default.ModelStepPayload);

    [Fact]
    public async Task A_max_tokens_stop_asks_for_the_rest_and_joins_the_text()
    {
        SkipWithoutDatabase();
        var agent = await AgentWithItemsAsync(0);
        var gateway = new ScriptedModelGateway()
            .Reply(TextEvent("Part one. "), DoneEvent(StopReason.MaxTokens))
            .Reply(TextEvent("Part two."), DoneEvent(StopReason.EndTurn));

        var result = await Runner(gateway).RunAsync(PgTurnRunner.Request(agent), Ct);

        Assert.Equal(TurnEndReason.FinalMessage, result.Reason);
        Assert.Equal("Part one. Part two.", result.Summary);
        Assert.Equal(2, gateway.Calls);
        Assert.Equal(2, result.StepCount);
        // The second request carries the cut answer and the continue prompt after the original message.
        Assert.Equal(3, gateway.Requests[1].Messages.Count);
        Assert.Equal(ModelRole.Assistant, gateway.Requests[1].Messages[1].Role);
        Assert.Equal(ModelRole.User, gateway.Requests[1].Messages[2].Role);
    }

    [Fact]
    public async Task A_recovered_turn_reuses_its_completed_model_step_without_a_gateway_call()
    {
        SkipWithoutDatabase();
        await new AgentLeaseRecovery(db.DataSource).RecoverExpiredAsync(Ct);
        var agent = await AgentWithItemsAsync(1);
        // The request the runner will build: one user message ("hello", the default assembler) and no offered tools.
        var hash = TurnStepHash.ModelRequest([new ModelMessage(ModelRole.User, "hello")], []);

        // A turn that finished its model call and then crashed before acting on the answer.
        Assert.True(await Leases.TryAcquireAsync(agent, "crashed-1", _lease, Ct));
        var crashed = await Turns.StartAsync(new TurnStart(agent, Guid.CreateVersion7(), TurnRole.Actor, "mention"), Ct);
        var n = await Steps.BeginAsync(crashed, TurnStepKind.Model, hash, ct: Ct);
        await Steps.CompleteAsync(crashed, n, ModelStepJson("Recovered answer", StopReason.EndTurn), Ct);
        Assert.Single(await Inbox.ClaimAsync(agent, "crashed-1", 1, Ct));
        await db.ExecAsync("UPDATE agent_lease SET expires_at = now() - interval '1 second' WHERE agent_id = @id", ("id", agent));
        var report = await new AgentLeaseRecovery(db.DataSource).RecoverExpiredAsync(Ct);
        Assert.True(report.TurnsAbandoned >= 1);
        Assert.Equal(TurnStatus.Abandoned, (await Turns.GetAsync(crashed, Ct))!.Status);

        var gateway = new ScriptedModelGateway();
        var items = await PgTurnRunner.PendingItemsAsync(db.DataSource, agent, Ct);
        var result = await Runner(gateway).RunAsync(PgTurnRunner.Request(agent, items), Ct);

        Assert.Equal(TurnEndReason.FinalMessage, result.Reason);
        Assert.Equal("Recovered answer", result.Summary);
        Assert.Equal(0, gateway.Calls);
        Assert.Equal(1, result.StepCount);
        Assert.Equal(1, await Inbox.CountAsync(agent, InboxState.Done, Ct));
        var reusedStep = Assert.Single(await Steps.ListAsync(result.TurnId, Ct));
        Assert.Equal(TurnStepStatus.Completed, reusedStep.Status);
        Assert.Contains("Recovered answer", reusedStep.ResponseJson);
        Assert.Null(await Leases.GetAsync(agent, Ct));
    }

    [Fact]
    public async Task A_wake_with_no_trigger_gc_posts_its_final_message_to_the_first_reply_target_that_names_a_gc()
    {
        SkipWithoutDatabase();
        var agent = await AgentWithItemsAsync(0);
        var gc = Guid.CreateVersion7();
        var posts = new FakePostSink();
        var targets = new[] { new FixedReplyTarget(null), new FixedReplyTarget(gc), new FixedReplyTarget(Guid.CreateVersion7()) };
        var gateway = new ScriptedModelGateway().Reply(FinalAnswer("Assigned card done."));

        var runner = PgTurnRunner.Create(db.DataSource, gateway, new RecordingToolDispatcher(), posts: posts, replyTargets: targets);

        var result = await runner.RunAsync(PgTurnRunner.Request(agent), Ct);

        Assert.Equal(TurnEndReason.FinalMessage, result.Reason);
        var post = Assert.Single(posts.Posts);
        Assert.Equal((agent, result.TurnId, gc.ToString("D"), "Assigned card done."), (post.AgentId, post.TurnId, post.GcId, post.Text));
    }

    [Fact]
    public async Task A_wake_with_no_trigger_gc_and_no_reply_target_completes_without_posting()
    {
        SkipWithoutDatabase();
        var agent = await AgentWithItemsAsync(0);
        var posts = new FakePostSink();
        var gateway = new ScriptedModelGateway().Reply(FinalAnswer("Nowhere to say it."));
        var runner = PgTurnRunner.Create(
            db.DataSource, gateway, new RecordingToolDispatcher(), posts: posts, replyTargets: [new FixedReplyTarget(null)]);

        var result = await runner.RunAsync(PgTurnRunner.Request(agent), Ct);

        Assert.Equal(TurnEndReason.FinalMessage, result.Reason);
        Assert.Empty(posts.Posts);
        Assert.Equal(TurnStatus.Completed, (await Turns.GetAsync(result.TurnId, Ct))!.Status);
        Assert.Null(await Leases.GetAsync(agent, Ct));
    }

    /// <summary>A reply target that answers with a fixed GC, or with null when it does not know the wake.</summary>
    private sealed class FixedReplyTarget(Guid? gc) : ITurnReplyTarget
    {
        public Task<Guid?> ResolveGcAsync(TurnRunRequest request, CancellationToken cancellationToken) => Task.FromResult(gc);
    }
}

/// <summary>Option checks that need no database.</summary>
public sealed class TurnRunnerOptionsTests
{
    [Fact]
    public void A_lease_that_does_not_outlive_the_wall_clock_is_refused()
    {
        var options = new TurnRunnerOptions { WallClock = TimeSpan.FromMinutes(5), LeaseDuration = TimeSpan.FromMinutes(5) };

        Assert.Throws<ArgumentException>(options.Validate);
    }

    [Fact]
    public void A_blank_idempotent_tool_name_is_refused()
    {
        Assert.Throws<ArgumentException>(new TurnRunnerOptions { IdempotentTools = [" "] }.Validate);
    }
}
