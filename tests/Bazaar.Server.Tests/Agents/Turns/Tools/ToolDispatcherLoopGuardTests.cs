using Bazaar.Contracts.Gateway;
using Bazaar.LoopGuard.Abstractions;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Tests.Security.Policy;

namespace Bazaar.Server.Tests.Agents.Turns.Tools;

/// <summary>The dispatcher feeds the loop guard (doc 06 "Loop guards"): repeated identical calls trip, a tool result clears ping-pong.</summary>
public sealed class ToolDispatcherLoopGuardTests
{
    private static readonly Guid _agentId = Guid.Parse("0196a6f0-0000-7000-8000-000000000501");
    private static readonly Guid _gcId = Guid.Parse("0196a6f0-0000-7000-8000-000000000502");
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    private static readonly PolicyDecision _allow = new(PolicyOutcome.Allow, PolicyReason.Autonomous);

    private static readonly Guid _turnId = Guid.Parse("0196a6f0-0000-7000-8000-000000000503");

    private static ToolDispatchRequest Request(string args, string callId, string? gcId = null, Guid? turn = null) =>
        new(_agentId, turn ?? _turnId, Guid.CreateVersion7(), TurnRole.Actor, new ModelToolCall(callId, "kanban.list", args), true, 0, gcId);

    private static ToolDispatcher Dispatcher(FakeTool tool, ILoopGuard guard, ILoopTripHandler? trips) =>
        new(
            new FakeToolRegistry(("kanban.list", tool)),
            new FakePolicyEngine(_allow),
            new FakeSessionTaintStore(SessionTaint.Clean),
            new FakeInFlightCallStore(),
            new FakeAuditLog(),
            new FixedClock(_now),
            loopGuard: guard,
            loopTrips: trips);

    [Fact]
    public async Task The_same_call_past_the_limit_is_refused_before_it_runs_and_the_trip_is_recorded_in_the_gc()
    {
        var tool = new FakeTool(_ => Task.FromResult("{}"));
        var trips = new RecordingTrips();
        var dispatcher = Dispatcher(tool, new LoopGuardFacade(TimeProvider.System, new LoopGuardOptions { RepeatToolCall = 2 }), trips);
        var gc = _gcId.ToString("D");

        Assert.Equal(ToolDispatchOutcome.Executed, (await dispatcher.InvokeAsync(Request("{}", "c1", gc), CancellationToken.None)).Outcome);
        Assert.Equal(ToolDispatchOutcome.Executed, (await dispatcher.InvokeAsync(Request("{}", "c2", gc), CancellationToken.None)).Outcome);
        var refused = await dispatcher.InvokeAsync(Request("{}", "c3", gc), CancellationToken.None);

        Assert.Equal(ToolDispatchOutcome.Denied, refused.Outcome);
        Assert.Equal("loop_guard:repeat_tool_call", refused.Reason);
        Assert.Equal(2, tool.RunCount);
        var trip = Assert.Single(trips.Trips);
        Assert.Equal((_gcId, "repeat_tool_call"), (trip.GcId, trip.Kind));
        Assert.Equal([_agentId], trip.AgentIds);
    }

    [Fact]
    public async Task The_same_call_in_each_of_several_turns_never_trips()
    {
        var tool = new FakeTool(_ => Task.FromResult("{}"));
        var trips = new RecordingTrips();
        var dispatcher = Dispatcher(tool, new LoopGuardFacade(TimeProvider.System, new LoopGuardOptions { RepeatToolCall = 2 }), trips);

        for (var turn = 0; turn < 5; turn++)
            Assert.Equal(ToolDispatchOutcome.Executed, (await dispatcher.InvokeAsync(Request("{}", "c" + turn, turn: Guid.CreateVersion7()), CancellationToken.None)).Outcome);

        Assert.Empty(trips.Trips);
        Assert.Equal(5, tool.RunCount);
    }

    [Fact]
    public async Task A_different_call_restarts_the_run_and_a_trip_without_a_gc_has_no_gc()
    {
        var tool = new FakeTool(_ => Task.FromResult("{}"));
        var trips = new RecordingTrips();
        var dispatcher = Dispatcher(tool, new LoopGuardFacade(TimeProvider.System, new LoopGuardOptions { RepeatToolCall = 1 }), trips);

        await dispatcher.InvokeAsync(Request("""{"a":1}""", "c1"), CancellationToken.None);
        Assert.Equal(ToolDispatchOutcome.Executed, (await dispatcher.InvokeAsync(Request("""{"a":2}""", "c2"), CancellationToken.None)).Outcome);
        Assert.Empty(trips.Trips);

        Assert.Equal(ToolDispatchOutcome.Denied, (await dispatcher.InvokeAsync(Request("""{"a":2}""", "c3"), CancellationToken.None)).Outcome);
        Assert.False(Assert.Single(trips.Trips).HasGc);
    }

    [Fact]
    public async Task A_tool_result_in_a_gc_is_reported_to_the_guard()
    {
        var guard = new RecordingGuard();
        var dispatcher = Dispatcher(new FakeTool(_ => Task.FromResult("{}")), guard, null);

        await dispatcher.InvokeAsync(Request("{}", "c1", _gcId.ToString("D")), CancellationToken.None);
        await dispatcher.InvokeAsync(Request("{}", "c2"), CancellationToken.None);

        Assert.Equal(2, guard.Events.OfType<ToolCall>().Count());
        Assert.Equal(_gcId, Assert.Single(guard.Events.OfType<ToolResult>()).GcId);
    }

    private sealed class RecordingTrips : ILoopTripHandler
    {
        public List<LoopTrip> Trips { get; } = [];

        public Task HandleAsync(LoopTrip trip, CancellationToken cancellationToken)
        {
            Trips.Add(trip);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingGuard : ILoopGuard
    {
        public List<LoopEvent> Events { get; } = [];

        public GuardVerdict Check(LoopEvent loopEvent)
        {
            Events.Add(loopEvent);
            return GuardVerdict.Ok;
        }

        public bool ScoredWakeWithinCap(string agentId) => true;
    }
}
