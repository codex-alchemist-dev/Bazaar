using Bazaar.Server.WorkLife.Scheduler.Abstractions;

namespace Bazaar.Server.WorkLife.Handover.Tests;

public sealed class HandoverDrainGateTests
{
    private static readonly Guid _agent = Guid.NewGuid();

    private sealed class Inner(bool done) : IDrainGate
    {
        public bool Done { get; set; } = done;

        public ValueTask<bool> IsDrainCompleteAsync(Guid agentId, CancellationToken ct) => ValueTask.FromResult(Done);
    }

    private static HandoverDrainGate Gate(Inner inner, FakePoster poster, HandoverOptions? options = null) =>
        new(inner, poster, options ?? new HandoverOptions(), TimeProvider.System);

    [Fact]
    public async Task A_live_turn_holds_the_drain_and_posts_no_note()
    {
        var poster = new FakePoster();
        var gate = Gate(new Inner(false), poster);

        Assert.False(await gate.IsDrainCompleteAsync(_agent, CancellationToken.None));
        Assert.Empty(poster.Calls);
    }

    [Fact]
    public async Task Drain_completes_once_the_note_is_posted()
    {
        var poster = new FakePoster();
        var gate = Gate(new Inner(true), poster);

        Assert.True(await gate.IsDrainCompleteAsync(_agent, CancellationToken.None));
        Assert.Equal("note", Assert.Single(poster.Calls).Kind);
    }

    [Fact]
    public async Task No_cards_or_no_gc_completes_the_drain_without_retrying()
    {
        var poster = new FakePoster();
        poster.Outcomes.Enqueue(HandoverPostOutcome.Nothing);

        Assert.True(await Gate(new Inner(true), poster).IsDrainCompleteAsync(_agent, CancellationToken.None));
        Assert.Single(poster.Calls);
    }

    [Fact]
    public async Task A_failed_post_retries_on_the_next_ticks_with_the_same_episode_then_gives_up()
    {
        var poster = new FakePoster();
        poster.Outcomes.Enqueue(HandoverPostOutcome.Failed);
        poster.Outcomes.Enqueue(HandoverPostOutcome.Failed);
        poster.Outcomes.Enqueue(HandoverPostOutcome.Failed);
        var gate = Gate(new Inner(true), poster);

        Assert.False(await gate.IsDrainCompleteAsync(_agent, CancellationToken.None));
        Assert.False(await gate.IsDrainCompleteAsync(_agent, CancellationToken.None));
        Assert.True(await gate.IsDrainCompleteAsync(_agent, CancellationToken.None));

        Assert.Equal(3, poster.Calls.Count);
        Assert.Single(poster.Calls.Select(c => c.Episode).Distinct());
    }

    [Fact]
    public async Task A_throwing_poster_counts_as_a_failure_and_never_throws_into_the_scheduler()
    {
        var poster = new FakePoster { Throw = true };
        var gate = Gate(new Inner(true), poster);

        Assert.False(await gate.IsDrainCompleteAsync(_agent, CancellationToken.None));
        Assert.False(await gate.IsDrainCompleteAsync(_agent, CancellationToken.None));
        Assert.True(await gate.IsDrainCompleteAsync(_agent, CancellationToken.None));
    }

    [Fact]
    public async Task The_next_drain_is_a_new_episode()
    {
        var poster = new FakePoster();
        var gate = Gate(new Inner(true), poster);

        await gate.IsDrainCompleteAsync(_agent, CancellationToken.None);
        await gate.IsDrainCompleteAsync(_agent, CancellationToken.None);

        Assert.Equal(2, poster.Calls.Select(c => c.Episode).Distinct().Count());
    }

    [Fact]
    public async Task Disabled_passes_straight_through()
    {
        var poster = new FakePoster();

        Assert.True(await Gate(new Inner(true), poster, new HandoverOptions { Enabled = false }).IsDrainCompleteAsync(_agent, CancellationToken.None));
        Assert.Empty(poster.Calls);
    }
}
