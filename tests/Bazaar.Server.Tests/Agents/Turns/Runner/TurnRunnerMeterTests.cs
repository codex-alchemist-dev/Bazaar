using System.Globalization;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Gateway.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Agents.Turns.Runner;

/// <summary>
/// The per-step meter and the past-deadline read (doc 06 "Harness profiles (Freehand adoption)", items 1 and 5). The runner runs over the
/// in-memory stores, so these tests need no database.
/// </summary>
public sealed class TurnRunnerMeterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ModelToolDefinition[] _catalogue = [new("read", "Reads.", """{"type":"object"}"""), new("shell", "Runs.", """{"type":"object"}""")];

    private static ScriptStep.Emit Finish(StopReason reason) => new(new ModelEvent.Done(reason, "test-model"));

    private static ScriptStep[] Calls(params string[] ids) =>
        [.. ids.SelectMany(id => new ScriptStep[]
        {
            new ScriptStep.Emit(new ModelEvent.ToolCallStart(id, "read")),
            new ScriptStep.Emit(new ModelEvent.ToolCallArgsDelta(id, "{}")),
            new ScriptStep.Emit(new ModelEvent.ToolCallEnd(id)),
        }), Finish(StopReason.ToolUse)];

    private static ScriptStep[] Text(string text) => [new ScriptStep.Emit(new ModelEvent.TextDelta(text)), Finish(StopReason.EndTurn)];

    private sealed class Harness(TurnRunnerOptions options)
    {
        public FakeProvider Provider { get; } = new();
        public FakeToolDispatcher Tools { get; } = new();
        public FakePostSink Posts { get; } = new();
        public FakeTimeProvider Time { get; } = new(DateTimeOffset.Parse("2026-12-18T12:00:00Z", CultureInfo.InvariantCulture));

        public Task<TurnRunOutcome> RunAsync(HarnessProfile profile = HarnessProfile.Guided)
        {
            var runner = new TurnRunner(
                new ToolResultPipelineTests.MemLeases(), new ToolResultPipelineTests.MemInbox(), new ToolResultPipelineTests.MemTurns(), new ToolResultPipelineTests.MemSteps(), new RunnerGateway(Provider), new FakeContextAssembler(), Tools, Posts, Time, options);
            var request = new TurnRunRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), TurnRole.Actor, "mention", [], "turn-a", "route", ["read", "shell"], TriggerGcId: "gc-1") { Profile = profile };
            return runner.RunAsync(request, Ct);
        }

        public string[] ToolTexts(int call) => [.. Provider.Calls[call].Messages.Where(m => m.Role == ModelRole.Tool).Select(m => m.Text)];
    }

    private static TurnRunnerOptions Options(bool meter = true) => new() { ToolCatalogue = _catalogue, Meter = meter };

    [Fact]
    public async Task The_meter_follows_only_the_last_tool_result_of_a_step_and_states_facts()
    {
        var h = new Harness(Options());
        h.Provider.EnqueueCall(Calls("c1", "c2"));
        h.Provider.EnqueueCall(Text("Done."));

        var outcome = await h.RunAsync();

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        var texts = h.ToolTexts(1);
        Assert.DoesNotContain("[bazaar]", texts[0], StringComparison.Ordinal);
        var meter = texts[1][texts[1].IndexOf("[bazaar]", StringComparison.Ordinal)..];
        Assert.StartsWith("[bazaar] step ", meter, StringComparison.Ordinal);
        Assert.Contains("/40 | context ~", meter, StringComparison.Ordinal);
        Assert.Contains(" | turn ", meter, StringComparison.Ordinal);
        Assert.Contains(" min elapsed, 10 min left", meter, StringComparison.Ordinal);
        // Facts only: tokens, never money.
        Assert.DoesNotContain("$", meter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_the_meter_off_tool_results_reach_the_model_unchanged()
    {
        var h = new Harness(Options(meter: false));
        h.Provider.EnqueueCall(Calls("c1"));
        h.Provider.EnqueueCall(Text("Done."));

        await h.RunAsync();

        Assert.Equal(["""{"ok":true}"""], h.ToolTexts(1));
    }

    [Fact]
    public async Task A_step_that_ends_past_the_deadline_is_read_once_with_no_tools_and_the_answer_is_posted()
    {
        var h = new Harness(Options(meter: false));
        h.Tools.Handler = (_, _) =>
        {
            // The command ran past the turn's wall clock.
            h.Time.Advance(TimeSpan.FromMinutes(15));
            return Task.FromResult(new ToolDispatchResult(ToolDispatchOutcome.Executed, """{"build":"passed"}"""));
        };
        h.Provider.EnqueueCall(Calls("c1"));
        h.Provider.EnqueueCall(Text("The build passed."));

        var outcome = await h.RunAsync();

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        Assert.Equal(2, h.Provider.Calls.Count);
        Assert.Empty(h.Provider.Calls[1].Tools);
        Assert.Equal("The build passed.", Assert.Single(h.Posts.Posts).Text);
    }

    [Fact]
    public async Task A_tool_call_in_the_past_deadline_read_is_not_run_and_the_turn_ends_on_the_wall_clock()
    {
        var h = new Harness(Options(meter: false));
        h.Tools.Handler = (_, _) =>
        {
            h.Time.Advance(TimeSpan.FromMinutes(15));
            return Task.FromResult(new ToolDispatchResult(ToolDispatchOutcome.Executed, """{"ok":true}"""));
        };
        h.Provider.EnqueueCall(Calls("c1"));
        h.Provider.EnqueueCall(Calls("c2"));

        var outcome = await h.RunAsync();

        Assert.Equal(TurnEndReason.WallClock, outcome.Reason);
        Assert.Single(h.Tools.Requests);
        Assert.Empty(h.Posts.Posts);
    }

    [Fact]
    public async Task A_freehand_turn_shows_its_own_cap_and_clock_and_no_turn_token_ceiling()
    {
        var h = new Harness(Options());
        h.Provider.EnqueueCall(Calls("c1"));
        h.Provider.EnqueueCall(Text("Done."));

        await h.RunAsync(HarnessProfile.Freehand);

        var text = Assert.Single(h.ToolTexts(1));
        var meter = text[text.IndexOf("[bazaar]", StringComparison.Ordinal)..];
        Assert.Contains("/200 | context ~", meter, StringComparison.Ordinal);
        Assert.DoesNotContain(" of ", meter, StringComparison.Ordinal);
        Assert.Contains(" min elapsed, 120 min left", meter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_freehand_turn_keeps_working_past_the_guided_clock_and_token_ceiling()
    {
        var h = new Harness(Options(meter: false) with { TokenCeiling = 1 });
        h.Tools.Handler = (_, _) =>
        {
            // Past the guided 10 minutes, well inside the freehand 2 hours.
            h.Time.Advance(TimeSpan.FromMinutes(30));
            return Task.FromResult(new ToolDispatchResult(ToolDispatchOutcome.Executed, """{"ok":true}"""));
        };
        ScriptStep usage = new ScriptStep.Emit(new ModelEvent.UsageReported(new GatewayTokenUsage(5_000, 0, 0, 0, 500, 0)));
        h.Provider.EnqueueCall([usage, .. Calls("c1")]);
        h.Provider.EnqueueCall([usage, .. Calls("c2")]);
        h.Provider.EnqueueCall(Text("Done."));

        var outcome = await h.RunAsync(HarnessProfile.Freehand);

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        Assert.Equal(2, h.Tools.Requests.Count);
        // Still inside its own clock, so the third call is offered tools again.
        Assert.Single(h.Provider.Calls[2].Tools);
    }
}
