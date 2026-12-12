using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;

namespace Bazaar.Server.WorkLife.Handover.Tests;

public sealed class HandoverDrainGateTests
{
    private static readonly Guid _agent = Guid.NewGuid();
    private static readonly DateTimeOffset _start = new(2026, 12, 12, 17, 0, 0, TimeSpan.Zero);

    private sealed class Inner(bool done) : IDrainGate
    {
        public bool Done { get; set; } = done;

        public ValueTask<bool> IsDrainCompleteAsync(Guid agentId, CancellationToken ct) => ValueTask.FromResult(Done);
    }

    private sealed class Rig
    {
        public Inner Inner { get; } = new(true);

        public FakePoster Poster { get; } = new();

        public FakeInbox Inbox { get; } = new();

        public FakeClock Clock { get; } = new(_start);

        public WrapUpRegistry Registry { get; } = new();

        public HandoverOptions Options { get; init; } = new();

        public HandoverCard[] Cards { get; init; } = [Fixtures.Make("Fix login", TaskState.InProgress)];

        public HandoverDrainGate Gate() => new(Inner, Poster, Options, Clock, new FakeCards(Cards), Registry, Inbox);

        public static ValueTask<bool> Tick(HandoverDrainGate gate) => gate.IsDrainCompleteAsync(_agent, CancellationToken.None);
    }

    private static class Fixtures
    {
        public static HandoverCard Make(string title, TaskState state) => Cards.Make(title, state);
    }

    [Fact]
    public async Task A_live_turn_holds_the_drain_and_does_nothing_else()
    {
        var rig = new Rig();
        rig.Inner.Done = false;

        Assert.False(await Rig.Tick(rig.Gate()));
        Assert.Empty(rig.Poster.Calls);
        Assert.Empty(rig.Inbox.Enqueued);
    }

    [Fact]
    public async Task An_agent_with_open_cards_gets_one_wrap_up_item_and_a_wake_allowance_and_the_drain_waits()
    {
        var rig = new Rig();
        var gate = rig.Gate();

        Assert.False(await Rig.Tick(gate));

        var item = Assert.Single(rig.Inbox.Enqueued);
        Assert.Equal(InboxKind.WrapUp, item.Kind);
        Assert.Equal((short)InboxPriority.Rank(InboxKind.WrapUp), item.Priority);
        Assert.StartsWith("wrapup:", item.SourceRef, StringComparison.Ordinal);
        Assert.True(rig.Registry.AllowsDrainWake(_agent));
        Assert.Empty(rig.Poster.Calls);

        // Still pending on the next tick: no second item, still waiting.
        Assert.False(await Rig.Tick(gate));
        Assert.Single(rig.Inbox.Enqueued);
    }

    [Fact]
    public async Task The_drain_ends_with_a_note_after_two_quiet_ticks_once_the_item_is_gone()
    {
        var rig = new Rig();
        var gate = rig.Gate();
        await Rig.Tick(gate);
        rig.Inbox.Pending.Clear();

        Assert.False(await Rig.Tick(gate));
        Assert.True(await Rig.Tick(gate));

        Assert.False(rig.Registry.AllowsDrainWake(_agent));
        Assert.Equal([WrapUpOutcome.Ran], rig.Poster.WrapUps);
    }

    [Fact]
    public async Task A_wrap_up_that_does_not_run_in_time_is_withdrawn_and_the_note_says_so()
    {
        var rig = new Rig { Options = new HandoverOptions { WrapUpMaxMinutes = 5 } };
        var gate = rig.Gate();
        await Rig.Tick(gate);
        rig.Clock.Now = _start.AddMinutes(4);
        Assert.False(await Rig.Tick(gate));
        rig.Clock.Now = _start.AddMinutes(5);

        Assert.True(await Rig.Tick(gate));

        Assert.Single(rig.Inbox.Completed);
        Assert.Empty(rig.Inbox.Pending);
        Assert.False(rig.Registry.AllowsDrainWake(_agent));
        Assert.Equal([WrapUpOutcome.TimedOut], rig.Poster.WrapUps);
    }

    [Fact]
    public async Task A_wrap_up_item_still_pending_after_a_restart_is_adopted_not_enqueued_again()
    {
        var rig = new Rig();
        rig.Inbox.Pending.Add(new Bazaar.Server.Agents.Data.InboxRow(Guid.NewGuid(), InboxKind.WrapUp, 1, null, null, "wrapup:old"));

        Assert.False(await Rig.Tick(rig.Gate()));

        Assert.Empty(rig.Inbox.Enqueued);
        Assert.True(rig.Registry.AllowsDrainWake(_agent));
    }

    [Fact]
    public async Task No_open_card_skips_the_wrap_up_and_posts_the_note_at_once()
    {
        var rig = new Rig { Cards = [] };

        Assert.True(await Rig.Tick(rig.Gate()));

        Assert.Empty(rig.Inbox.Enqueued);
        Assert.Equal([WrapUpOutcome.Skipped], rig.Poster.WrapUps);
    }

    [Fact]
    public async Task Switched_off_skips_the_wrap_up()
    {
        var rig = new Rig { Options = new HandoverOptions { WrapUpEnabled = false } };

        Assert.True(await Rig.Tick(rig.Gate()));

        Assert.Empty(rig.Inbox.Enqueued);
        Assert.Equal([WrapUpOutcome.Skipped], rig.Poster.WrapUps);
    }

    [Fact]
    public async Task No_inbox_store_skips_the_wrap_up()
    {
        var rig = new Rig();
        var gate = new HandoverDrainGate(rig.Inner, rig.Poster, rig.Options, rig.Clock, new FakeCards(rig.Cards), rig.Registry);

        Assert.True(await Rig.Tick(gate));
        Assert.Equal([WrapUpOutcome.Skipped], rig.Poster.WrapUps);
    }

    [Fact]
    public async Task A_failed_post_retries_on_the_next_ticks_with_the_same_episode_then_gives_up()
    {
        var rig = new Rig { Cards = [] };
        rig.Poster.Outcomes.Enqueue(HandoverPostOutcome.Failed);
        rig.Poster.Outcomes.Enqueue(HandoverPostOutcome.Failed);
        rig.Poster.Outcomes.Enqueue(HandoverPostOutcome.Failed);
        var gate = rig.Gate();

        Assert.False(await Rig.Tick(gate));
        Assert.False(await Rig.Tick(gate));
        Assert.True(await Rig.Tick(gate));

        Assert.Equal(3, rig.Poster.Calls.Count);
        Assert.Single(rig.Poster.Calls.Select(c => c.Episode).Distinct());
    }

    [Fact]
    public async Task A_throwing_poster_never_throws_into_the_scheduler()
    {
        var rig = new Rig { Cards = [] };
        rig.Poster.Throw = true;
        var gate = rig.Gate();

        Assert.False(await Rig.Tick(gate));
        Assert.False(await Rig.Tick(gate));
        Assert.True(await Rig.Tick(gate));
    }

    [Fact]
    public async Task The_next_drain_is_a_new_episode()
    {
        var rig = new Rig { Cards = [] };
        var gate = rig.Gate();

        await Rig.Tick(gate);
        await Rig.Tick(gate);

        Assert.Equal(2, rig.Poster.Calls.Select(c => c.Episode).Distinct().Count());
    }

    [Fact]
    public async Task Disabled_passes_straight_through()
    {
        var rig = new Rig { Options = new HandoverOptions { Enabled = false } };

        Assert.True(await Rig.Tick(rig.Gate()));
        Assert.Empty(rig.Poster.Calls);
        Assert.Empty(rig.Inbox.Enqueued);
    }
}
