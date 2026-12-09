using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Tests.Agents.Data;
using Bazaar.Server.Tests.Agents.Turns.Runner;
using Bazaar.Testing.Postgres;
using static Bazaar.Server.Tests.Agents.Turns.ScriptedModelGateway;

namespace Bazaar.Server.Tests.Agents.Turns;

/// <summary>
/// The run request as the runner reads it, against PostgreSQL: the context assembler's inputs, the inbox items a run claims,
/// the step-cap override and the tools offered by role. Ported from the retired turn adapter's tests.
/// </summary>
public sealed class TurnRunRequestTests(AgentDb db) : IClassFixture<AgentDb>
{
    private static readonly ModelToolDefinition _read = new("read_note", "Reads a note.", """{"type":"object"}""");
    private static readonly ModelToolDefinition _write = new("write_note", "Writes a note.", """{"type":"object"}""");

    private AgentRepository Agents => new(db.DataSource);

    private TurnRepository Turns => new(db.DataSource, Bazaar.Server.Tests.Souls.SoulDb.Shared);

    private InboxRepository Inbox => new(db.DataSource);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private TurnRunner Runner(ScriptedModelGateway gateway, TurnRunnerOptions? options = null, ITurnContextAssembler? assembler = null) =>
        PgTurnRunner.Create(db.DataSource, gateway, new RecordingToolDispatcher(), options, assembler: assembler);

    /// <summary>Enqueues one pending mention item for <paramref name="agent"/> and returns its id.</summary>
    private async Task<Guid> EnqueueAsync(Guid agent, string tag)
    {
        var sourceRef = $"request-{tag}-{Guid.NewGuid():N}";
        await Inbox.EnqueueAsync(new InboxEnqueue(agent, "mention", 1, SourceRef: sourceRef), Ct);
        return await db.ScalarAsync<Guid>(
            "SELECT inbox_item_id FROM inbox_item WHERE agent_id = @id AND source_ref = @ref", ("id", agent), ("ref", sourceRef));
    }

    private Task<string> StateAsync(Guid itemId) =>
        db.ScalarAsync<string>("SELECT state FROM inbox_item WHERE inbox_item_id = @id", ("id", itemId));

    /// <summary>Records the turn id it is given and answers with one message ("hi").</summary>
    private sealed class RecordingAssembler(List<Guid> turnIds) : ITurnContextAssembler
    {
        public Task<ContextPlan> BuildAsync(TurnContextRequest request, CancellationToken cancellationToken)
        {
            turnIds.Add(request.TurnId);
            return Task.FromResult(new ContextPlan([new ModelMessage(ModelRole.User, "hi")], "{}"));
        }
    }

    /// <summary>Returns no messages at all.</summary>
    private sealed class EmptyAssembler : ITurnContextAssembler
    {
        public Task<ContextPlan> BuildAsync(TurnContextRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new ContextPlan([], "{}"));
    }

    [Fact]
    public async Task The_context_is_built_after_the_turn_starts_and_gets_its_id()
    {
        SkipWithoutDatabase();
        var agent = await Agents.CreateAsync("assembler", null, Ct);
        var seen = new List<Guid>();
        var gateway = new ScriptedModelGateway().Reply(FinalAnswer("ok"));

        var result = await Runner(gateway, assembler: new RecordingAssembler(seen)).RunAsync(PgTurnRunner.Request(agent), Ct);

        Assert.Equal(TurnEndReason.FinalMessage, result.Reason);
        Assert.Equal([result.TurnId], seen);
        Assert.Equal("hi", gateway.Requests[0].Messages[0].Text);
        Assert.Equal(TurnStatus.Completed, (await Turns.GetAsync(result.TurnId, Ct))!.Status);
    }

    [Fact]
    public async Task A_context_with_no_messages_fails_the_turn_without_a_model_call()
    {
        SkipWithoutDatabase();
        var agent = await Agents.CreateAsync("empty-context", null, Ct);
        var gateway = new ScriptedModelGateway();

        var result = await Runner(gateway, assembler: new EmptyAssembler()).RunAsync(PgTurnRunner.Request(agent), Ct);

        Assert.NotEqual(TurnEndReason.FinalMessage, result.Reason);
        Assert.Equal(0, gateway.Calls);
    }

    [Fact]
    public async Task A_step_cap_override_lowers_the_ceiling_for_one_run_and_records_the_step_cap()
    {
        SkipWithoutDatabase();
        var agent = await Agents.CreateAsync("override", null, Ct);
        // Two continuation answers would take two steps; the override allows one, so the second is never called.
        var gateway = new ScriptedModelGateway()
            .Reply(TextEvent("part "), DoneEvent(StopReason.MaxTokens))
            .Reply(TextEvent("more"), DoneEvent(StopReason.MaxTokens));
        var request = PgTurnRunner.Request(agent) with { StepCapOverride = 1 };

        var result = await Runner(gateway).RunAsync(request, Ct);

        Assert.Equal(TurnEndReason.StepCap, result.Reason);
        Assert.Equal(1, gateway.Calls);
        Assert.Equal(TurnStatus.Failed, (await Turns.GetAsync(result.TurnId, Ct))!.Status);
    }

    [Fact]
    public async Task A_step_cap_override_above_the_configured_cap_does_not_raise_it()
    {
        SkipWithoutDatabase();
        var agent = await Agents.CreateAsync("override-high", null, Ct);
        var gateway = new ScriptedModelGateway().Reply(TextEvent("a"), DoneEvent(StopReason.MaxTokens));
        var request = PgTurnRunner.Request(agent) with { StepCapOverride = 50 };

        var result = await Runner(gateway, new TurnRunnerOptions { StepCap = 1 }).RunAsync(request, Ct);

        Assert.Equal(TurnEndReason.StepCap, result.Reason);
        Assert.Equal(1, gateway.Calls);
    }

    [Fact]
    public async Task A_request_that_names_inbox_items_claims_exactly_those_and_completes_them()
    {
        SkipWithoutDatabase();
        var agent = await Agents.CreateAsync("request-items", null, Ct);
        var first = await EnqueueAsync(agent, "a");
        var second = await EnqueueAsync(agent, "b");
        var untouched = await EnqueueAsync(agent, "c");

        var result = await Runner(new ScriptedModelGateway().Reply(FinalAnswer("ok")))
            .RunAsync(PgTurnRunner.Request(agent, [first, second]), Ct);

        Assert.Equal(TurnEndReason.FinalMessage, result.Reason);
        Assert.Equal("done", await StateAsync(first));
        Assert.Equal("done", await StateAsync(second));
        Assert.Equal("pending", await StateAsync(untouched));
    }

    [Fact]
    public async Task An_actor_turn_is_offered_the_allowlisted_tools_only()
    {
        SkipWithoutDatabase();
        var agent = await Agents.CreateAsync("request-tools", null, Ct);
        var gateway = new ScriptedModelGateway().Reply(FinalAnswer("ok"));
        var options = new TurnRunnerOptions { ToolCatalogue = [_read, _write] };
        var request = PgTurnRunner.Request(agent) with { ToolAllowlist = ["write_note"] };

        await Runner(gateway, options).RunAsync(request, Ct);

        Assert.Equal(["write_note"], gateway.Requests[0].Tools.Select(t => t.Name));
    }

    [Fact]
    public async Task A_reader_turn_is_offered_no_tools()
    {
        SkipWithoutDatabase();
        var agent = await Agents.CreateAsync("request-reader", null, Ct);
        var gateway = new ScriptedModelGateway().Reply(FinalAnswer("ok"));
        var options = new TurnRunnerOptions { ToolCatalogue = [_read, _write] };
        var request = PgTurnRunner.Request(agent) with { Role = TurnRole.Reader, ToolAllowlist = ["read_note", "write_note"] };

        await Runner(gateway, options).RunAsync(request, Ct);

        Assert.Empty(gateway.Requests[0].Tools);
    }
}
