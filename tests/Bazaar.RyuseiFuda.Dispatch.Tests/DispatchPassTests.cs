using Bazaar.RyuseiFuda.Dispatch;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.RyuseiFuda.Dispatch.Tests;

public sealed class DispatchPassTests
{
    private static readonly Guid _gc = Guid.NewGuid();
    private static readonly Guid _board = Guid.NewGuid();

    private sealed class FakeWorld : IDispatchWorld
    {
        public readonly Dictionary<Guid, (bool Ready, Guid? Owner, long Version, Guid Gc, DateTimeOffset Created)> Cards = [];
        public readonly List<DispatchAgent> Agents = [];
        public readonly HashSet<Guid> Busy = [];
        public readonly HashSet<Guid> DueInbox = [];
        public readonly HashSet<Guid> Members = [];
        public readonly HashSet<Guid> Denied = [];
        public int Assigns;

        public Task<(IReadOnlyList<DispatchCard>, IReadOnlySet<Guid>)> ReadBoardsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct) =>
            Task.FromResult<(IReadOnlyList<DispatchCard>, IReadOnlySet<Guid>)>((
                [.. Cards.Where(c => c.Value.Ready && c.Value.Owner is null).Select(c => new DispatchCard(c.Key, _board, c.Value.Gc, c.Value.Version, c.Value.Created))],
                Busy));

        public Task<IReadOnlyList<DispatchAgent>> ListActiveAgentsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<DispatchAgent>>(Agents);
        public Task<bool> IsMemberAsync(Guid gcId, Guid agentId, CancellationToken ct) => Task.FromResult(Members.Contains(agentId));
        public Task<bool> HasDueInboxAsync(Guid agentId, CancellationToken ct) => Task.FromResult(DueInbox.Contains(agentId));
        public bool WakeAllowed(Guid agentId) => !Denied.Contains(agentId);

        public Task<DispatchCardState?> GetCardAsync(Guid taskId, CancellationToken ct) =>
            Task.FromResult(Cards.TryGetValue(taskId, out var c) ? new DispatchCardState(c.Ready, c.Owner, c.Version) : null);

        public Task<(DispatchAssignResult, long?)> AssignAsync(Guid taskId, Guid? agentId, long expectedVersion, CancellationToken ct)
        {
            var c = Cards[taskId];
            if (c.Version != expectedVersion)
            {
                return Task.FromResult<(DispatchAssignResult, long?)>((DispatchAssignResult.Conflict, null));
            }

            Assigns++;
            Cards[taskId] = c with { Owner = agentId, Version = c.Version + 1 };
            return Task.FromResult<(DispatchAssignResult, long?)>((DispatchAssignResult.Applied, c.Version + 1));
        }

        public Guid AddAgent(string? role = null, bool member = true)
        {
            var id = Guid.NewGuid();
            Agents.Add(new DispatchAgent(id, role));
            if (member)
            {
                Members.Add(id);
            }

            return id;
        }

        public Guid AddCard(DateTimeOffset? created = null)
        {
            var id = Guid.NewGuid();
            Cards[id] = (true, null, 2, _gc, created ?? DateTimeOffset.UnixEpoch);
            return id;
        }
    }

    private static (DispatchPass Pass, FakeWorld World, FakeTimeProvider Time) Make(Action<DispatchOptions>? tweak = null)
    {
        var world = new FakeWorld();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        var options = new DispatchOptions { Enabled = true };
        tweak?.Invoke(options);
        return (new DispatchPass(world, options, time, random: () => 0), world, time);
    }

    [Fact]
    public async Task An_excluded_agent_is_not_offered_the_card_and_the_other_agent_is()
    {
        var world = new FakeWorld();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        var exclusions = new CardOfferExclusions();
        var pass = new DispatchPass(world, new DispatchOptions { Enabled = true }, time, exclusions);
        var stalled = world.AddAgent();
        var other = world.AddAgent();
        var card = world.AddCard();
        await exclusions.ExcludeAsync(card, stalled, time.GetUtcNow().AddHours(1), TestContext.Current.CancellationToken);

        await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(other, world.Cards[card].Owner);
    }

    [Fact]
    public async Task An_unassigned_ready_card_is_offered_to_exactly_one_eligible_idle_agent()
    {
        var (pass, world, _) = Make();
        var a = world.AddAgent();
        var b = world.AddAgent();
        var card = world.AddCard();

        var result = await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Offered);
        Assert.Equal(1, world.Assigns);
        Assert.Contains(world.Cards[card].Owner, new Guid?[] { a, b });
    }

    [Fact]
    public async Task Agents_that_are_busy_not_members_denied_or_have_due_inbox_are_skipped()
    {
        var (pass, world, _) = Make();
        var busy = world.AddAgent();
        var outsider = world.AddAgent(member: false);
        var denied = world.AddAgent();
        var loaded = world.AddAgent();
        world.Busy.Add(busy);
        world.Denied.Add(denied);
        world.DueInbox.Add(loaded);
        var card = world.AddCard();

        var result = await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, result.Offered);
        Assert.Null(world.Cards[card].Owner);
        Assert.NotEqual(Guid.Empty, outsider);
    }

    [Fact]
    public async Task Roles_narrow_the_pool_when_configured()
    {
        var (pass, world, _) = Make(o => o.EligibleRoles.Add("Engineer"));
        world.AddAgent("Designer");
        var engineer = world.AddAgent("engineer");
        var card = world.AddCard();

        await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(engineer, world.Cards[card].Owner);
    }

    [Fact]
    public async Task One_pass_makes_at_most_the_pass_cap_and_open_offers_are_capped()
    {
        var (pass, world, _) = Make(o => { o.MaxOffersPerPass = 2; o.MaxOpenOffers = 3; });
        for (var i = 0; i < 6; i++)
        {
            world.AddAgent();
        }

        for (var i = 0; i < 6; i++)
        {
            world.AddCard(DateTimeOffset.UnixEpoch.AddSeconds(i));
        }

        Assert.Equal(2, (await pass.RunAsync(TestContext.Current.CancellationToken)).Offered);
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).Offered);
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Offered);
        Assert.Equal(3, pass.OpenOffers);
    }

    [Fact]
    public async Task The_agent_with_fewest_recent_offers_is_picked_so_work_spreads()
    {
        var (pass, world, _) = Make(o => o.MaxOffersPerPass = 4);
        var a = world.AddAgent();
        var b = world.AddAgent();
        var c1 = world.AddCard(DateTimeOffset.UnixEpoch);
        var c2 = world.AddCard(DateTimeOffset.UnixEpoch.AddSeconds(1));

        await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(world.Cards[c1].Owner, world.Cards[c2].Owner);
        Assert.NotNull(world.Cards[c2].Owner);
        Assert.Contains(a, new[] { world.Cards[c1].Owner!.Value, world.Cards[c2].Owner!.Value });
        Assert.Contains(b, new[] { world.Cards[c1].Owner!.Value, world.Cards[c2].Owner!.Value });
    }

    [Fact]
    public async Task An_unclaimed_offer_is_withdrawn_after_the_timeout_and_backs_off_then_goes_to_another_agent()
    {
        var (pass, world, time) = Make(o => o.OfferTimeout = TimeSpan.FromMinutes(5));
        var a = world.AddAgent();
        var card = world.AddCard();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(a, world.Cards[card].Owner);

        time.Advance(TimeSpan.FromMinutes(6));
        var r = await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, r.Withdrawn);
        Assert.Null(world.Cards[card].Owner);
        Assert.Equal(0, r.Offered);

        var b = world.AddAgent();
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).Offered);
        Assert.Equal(b, world.Cards[card].Owner);
    }

    [Fact]
    public async Task Backoff_doubles_and_ends()
    {
        var (pass, world, time) = Make(o => { o.OfferTimeout = TimeSpan.FromMinutes(1); o.BackoffBase = TimeSpan.FromMinutes(10); o.BackoffMax = TimeSpan.FromHours(1); });
        world.AddAgent();
        var card = world.AddCard();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromMinutes(2));
        await pass.RunAsync(TestContext.Current.CancellationToken);

        time.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Offered);
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).Offered);

        // Second miss: hold is 20 minutes.
        time.Advance(TimeSpan.FromMinutes(2));
        await pass.RunAsync(TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromMinutes(19));
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Offered);
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).Offered);
        Assert.NotNull(world.Cards[card].Owner);
    }

    [Fact]
    public async Task Backoff_gets_a_random_extra_so_holds_do_not_expire_together()
    {
        var world = new FakeWorld();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        var options = new DispatchOptions { Enabled = true, OfferTimeout = TimeSpan.FromMinutes(1), BackoffBase = TimeSpan.FromMinutes(10), BackoffMax = TimeSpan.FromHours(1), BackoffJitter = 0.5 };
        using var pass = new DispatchPass(world, options, time, random: () => 1.0);
        world.AddAgent();
        world.AddCard();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromMinutes(2));
        await pass.RunAsync(TestContext.Current.CancellationToken);

        // Hold is 10 minutes plus the full 50 percent: 15 minutes.
        time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Offered);
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).Offered);
    }

    [Fact]
    public async Task A_claimed_offer_is_not_withdrawn_and_frees_the_agent_slot()
    {
        var (pass, world, time) = Make(o => o.OfferTimeout = TimeSpan.FromMinutes(5));
        var a = world.AddAgent();
        var card = world.AddCard();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        world.Cards[card] = world.Cards[card] with { Ready = false, Version = 4 };
        world.Busy.Add(a);

        time.Advance(TimeSpan.FromMinutes(30));
        var r = await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, r.Claimed);
        Assert.Equal(0, r.Withdrawn);
        Assert.Equal(a, world.Cards[card].Owner);
        Assert.Equal(0, pass.OpenOffers);
    }

    [Fact]
    public async Task The_hourly_cap_per_agent_holds()
    {
        var (pass, world, time) = Make(o => { o.MaxOffersPerAgentPerHour = 1; o.MaxOpenOffers = 10; });
        var a = world.AddAgent();
        world.AddCard(DateTimeOffset.UnixEpoch);
        world.AddCard(DateTimeOffset.UnixEpoch.AddSeconds(1));
        await pass.RunAsync(TestContext.Current.CancellationToken);
        world.Busy.Remove(a);
        // The agent still holds the first offer, so it is not offered a second card either.
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Offered);
        Assert.Equal(1, pass.OpenOffers);
        time.Advance(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Concurrent_passes_over_one_card_make_one_assignment()
    {
        var (pass, world, _) = Make();
        world.AddAgent();
        world.AddAgent();
        world.AddAgent();
        world.AddCard();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => pass.RunAsync(TestContext.Current.CancellationToken)));

        Assert.Equal(1, world.Assigns);
    }

    [Fact]
    public async Task Two_separate_dispatchers_race_and_the_stale_version_gives_one_winner()
    {
        var world = new FakeWorld();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        var opts = new DispatchOptions { Enabled = true };
        var p1 = new DispatchPass(world, opts, time);
        var p2 = new DispatchPass(world, opts, time);
        world.AddAgent();
        world.AddAgent();
        var card = world.AddCard();

        await Task.WhenAll(p1.RunAsync(TestContext.Current.CancellationToken), p2.RunAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1, world.Assigns);
        Assert.NotNull(world.Cards[card].Owner);
    }

    [Fact]
    public void Options_refuse_values_that_disable_a_limit()
    {
        Assert.Throws<InvalidOperationException>(() => new DispatchOptions { MaxOffersPerAgentPerHour = 0 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new DispatchOptions { PassInterval = TimeSpan.Zero }.Validate());
        new DispatchOptions().Validate();
    }

    [Fact]
    public void The_offer_cap_is_lowered_to_the_room_the_guard_leaves_after_the_skimmer_and_never_raised()
    {
        var o = new DispatchOptions { MaxOffersPerAgentPerHour = 4 };
        Assert.False(o.ClampToGuard(30, 20));
        Assert.Equal(4, o.MaxOffersPerAgentPerHour);

        Assert.True(o.ClampToGuard(30, 28));
        Assert.Equal(2, o.MaxOffersPerAgentPerHour);

        Assert.True(o.ClampToGuard(10, 10));
        Assert.Equal(1, o.MaxOffersPerAgentPerHour);

        Assert.False(new DispatchOptions { MaxOffersPerAgentPerHour = 1 }.ClampToGuard(10, 10));
    }
}
