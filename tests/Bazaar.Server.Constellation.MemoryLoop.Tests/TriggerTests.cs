using Microsoft.Extensions.Configuration;
using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.WorkLife;

namespace Bazaar.Server.Constellation.MemoryLoop.Tests;

public sealed class TriggerTests
{
    private static readonly Guid _agent = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly DateTimeOffset _at = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    private sealed class Recorder : IAvailabilityTransitionSink
    {
        public int Seen { get; private set; }

        public ValueTask OnTransitionAsync(Guid agentId, AvailabilityTransition transition, DateTimeOffset at, CancellationToken ct)
        {
            Seen++;
            return ValueTask.CompletedTask;
        }
    }

    private static AvailabilityTransition Transition(AvailabilityMachineState state, string reason, bool applied = true) =>
        new(new AvailabilitySnapshot(state, [], 1, reason), applied, reason);

    private static (MemoryLoopTransitionSink Sink, MemoryLoopJobs Jobs, ShiftRecallGate Gate, Recorder Inner) Make(bool consolidation = true, bool recall = true)
    {
        var jobs = new MemoryLoopJobs();
        var gate = new ShiftRecallGate();
        var inner = new Recorder();
        var options = new MemoryLoopOptions { ConsolidationEnabled = consolidation, RecallEnabled = recall };
        return (new MemoryLoopTransitionSink(inner, jobs, gate, options), jobs, gate, inner);
    }

    [Theory]
    [InlineData(AvailabilityMachineState.Break)]
    [InlineData(AvailabilityMachineState.Off)]
    [InlineData(AvailabilityMachineState.Vacation)]
    public async Task A_finished_drain_queues_the_agents_consolidation(AvailabilityMachineState rest)
    {
        var (sink, jobs, _, inner) = Make();
        var ct = TestContext.Current.CancellationToken;

        await sink.OnTransitionAsync(_agent, Transition(rest, "drain complete"), _at, ct);

        Assert.Equal(1, inner.Seen);
        Assert.Equal(_agent, await jobs.DequeueAsync(ct));
    }

    [Fact]
    public async Task Nothing_is_queued_when_consolidation_is_off()
    {
        var (sink, jobs, _, _) = Make(consolidation: false);

        await sink.OnTransitionAsync(_agent, Transition(AvailabilityMachineState.Off, "drain complete"), _at, TestContext.Current.CancellationToken);

        Assert.True(jobs.TryEnqueue(_agent), "the queue must have been empty");
    }

    [Fact]
    public async Task A_transition_that_was_not_applied_or_is_not_a_finished_drain_queues_nothing()
    {
        var (sink, jobs, _, _) = Make();
        var ct = TestContext.Current.CancellationToken;

        await sink.OnTransitionAsync(_agent, Transition(AvailabilityMachineState.Off, "drain complete", applied: false), _at, ct);
        await sink.OnTransitionAsync(_agent, Transition(AvailabilityMachineState.Draining, "ShiftEnd: draining"), _at, ct);
        await sink.OnTransitionAsync(_agent, Transition(AvailabilityMachineState.OnShift, "rate limited"), _at, ct);

        // A fresh enqueue succeeds only if nothing was pending.
        Assert.True(jobs.TryEnqueue(_agent));
    }

    [Fact]
    public async Task A_second_rest_while_a_job_waits_adds_no_second_job()
    {
        var (sink, jobs, _, _) = Make();
        var ct = TestContext.Current.CancellationToken;

        await sink.OnTransitionAsync(_agent, Transition(AvailabilityMachineState.Off, "drain complete"), _at, ct);
        await sink.OnTransitionAsync(_agent, Transition(AvailabilityMachineState.Off, "drain complete"), _at, ct);

        Assert.Equal(_agent, await jobs.DequeueAsync(ct));
        Assert.True(jobs.TryEnqueue(_agent));
    }

    [Theory]
    [InlineData("ScheduleStart: on shift")]
    [InlineData("BreakEnd: on shift")]
    [InlineData("owner emergency")]
    public async Task Entering_the_shift_arms_the_recall_once(string reason)
    {
        var (sink, _, gate, _) = Make();
        Assert.True(gate.TryConsume(_agent));

        await sink.OnTransitionAsync(_agent, Transition(AvailabilityMachineState.OnShift, reason), _at, TestContext.Current.CancellationToken);

        Assert.True(gate.TryConsume(_agent));
        Assert.False(gate.TryConsume(_agent));
    }

    [Fact]
    public async Task An_overlay_change_on_shift_does_not_arm_the_recall()
    {
        var (sink, _, gate, _) = Make();
        Assert.True(gate.TryConsume(_agent));

        await sink.OnTransitionAsync(_agent, Transition(AvailabilityMachineState.OnShift, "rate limited"), _at, TestContext.Current.CancellationToken);

        Assert.False(gate.TryConsume(_agent));
    }

    [Fact]
    public void An_agent_not_seen_since_start_gets_one_recall_for_its_first_turn()
    {
        var gate = new ShiftRecallGate();

        Assert.True(gate.TryConsume(_agent));
        Assert.False(gate.TryConsume(_agent));
    }

    [Fact]
    public void Options_default_to_episodes_and_recall_on_and_consolidation_off_and_read_overrides()
    {
        var defaults = MemoryLoopOptions.Read(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        Assert.True(defaults.EpisodesEnabled);
        Assert.True(defaults.RecallEnabled);
        Assert.False(defaults.ConsolidationEnabled);
        Assert.Equal(10, defaults.MaxMinutes);
        Assert.Equal(50000, defaults.MaxTokens);

        var set = MemoryLoopOptions.Read(new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:MemoryLoop:Consolidation:Enabled"] = "true",
            ["Bazaar:MemoryLoop:Consolidation:MaxMinutes"] = "3",
            ["Bazaar:MemoryLoop:Consolidation:MaxTokens"] = "bad",
            ["Bazaar:MemoryLoop:Recall:MaxNotes"] = "2",
            ["Bazaar:MemoryLoop:EpisodesEnabled"] = "false",
        }).Build());
        Assert.True(set.ConsolidationEnabled);
        Assert.Equal(3, set.MaxMinutes);
        Assert.Equal(50000, set.MaxTokens);
        Assert.Equal(2, set.RecallMaxNotes);
        Assert.False(set.EpisodesEnabled);
    }
}
