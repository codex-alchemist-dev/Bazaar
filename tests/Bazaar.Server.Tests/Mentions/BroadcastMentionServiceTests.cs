using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Mentions;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Mentions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Mentions;

/// <summary>@here and @all: the shared check (policy, rate, fail-closed) and the in-memory rate counter (docs/design/01 "Mentions").</summary>
public sealed class BroadcastMentionServiceTests
{
    private static readonly Guid _gc = Guid.CreateVersion7();
    private static readonly Guid _owner = Guid.CreateVersion7();
    private static readonly Guid _agent = Guid.CreateVersion7();
    private static readonly Guid _human = Guid.CreateVersion7();
    private static readonly Guid _other = Guid.CreateVersion7();
    private static readonly Guid[] _members = [_owner, _agent, _human, _other];

    private static readonly BroadcastLimits _default = new(BroadcastPolicy.OwnerAndAgentsRateLimited, 2);

    private static GcViewer Owner => new(_owner, PrincipalKind.Owner);

    private static GcViewer Agent => new(_agent, PrincipalKind.Agent);

    private static GcViewer Human => new(_human, PrincipalKind.Human);

    private static BroadcastMentionService Service(BroadcastLimits? limits, IBroadcastRateCounter? counter = null) =>
        new(limits is null ? null : new FixedLimits(limits), counter);

    private static ValueTask<BroadcastOutcome> Eval(BroadcastMentionService service, GcViewer author, string text) =>
        service.EvaluateAsync(_gc, author, text, _members, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Text_without_a_broadcast_handle_is_no_broadcast()
    {
        var outcome = await Eval(Service(_default, new InMemoryBroadcastRateCounter()), Agent, "hello @ana, nothing wide, a@here.com");

        Assert.False(outcome.Requested);
        Assert.Empty(outcome.Targets);
    }

    [Theory]
    [InlineData("ping @here now")]
    [InlineData("@ALL: standup")]
    [InlineData("(@all)")]
    public async Task The_owner_broadcasts_to_every_active_member_but_themself_whatever_the_policy(string text)
    {
        var outcome = await Eval(Service(BroadcastLimits.OwnerOnly), Owner, text);

        Assert.True(outcome.Applies);
        Assert.Equal(new[] { _agent, _human, _other }.Order(), outcome.Targets.Order());
    }

    [Fact]
    public async Task The_owner_still_broadcasts_when_the_settings_cannot_answer()
    {
        var outcome = await Eval(Service(null), Owner, "@all");

        Assert.True(outcome.Applies);
        Assert.Equal(3, outcome.Targets.Count);
    }

    [Fact]
    public async Task A_human_co_member_never_broadcasts_and_the_text_is_not_refused()
    {
        var outcome = await Eval(Service(_default, new InMemoryBroadcastRateCounter()), Human, "@all look");

        Assert.True(outcome.Requested);
        Assert.False(outcome.Applies);
        Assert.Equal(BroadcastDenial.HumanMemberNotAllowed, outcome.Denial);
        Assert.Empty(outcome.Targets);
    }

    [Fact]
    public async Task An_agent_broadcasts_up_to_the_rate_and_is_then_denied_until_the_window_slides()
    {
        var clock = new FakeTimeProvider();
        var counter = new InMemoryBroadcastRateCounter(clock);
        var service = Service(_default, counter);

        for (var i = 0; i < 2; i++)
        {
            var allowed = await Eval(service, Agent, "@here");
            Assert.True(allowed.Applies);
            Assert.DoesNotContain(_agent, allowed.Targets);
            service.RecordUsed(_gc, Agent, allowed);
        }

        var over = await Eval(service, Agent, "@here");
        Assert.Equal(BroadcastDenial.RateLimited, over.Denial);
        Assert.Empty(over.Targets);

        clock.Advance(TimeSpan.FromMinutes(61));
        Assert.True((await Eval(service, Agent, "@here")).Applies);
    }

    [Fact]
    public async Task The_owner_is_not_rate_limited_or_counted()
    {
        var counter = new InMemoryBroadcastRateCounter();
        var service = Service(_default, counter);

        for (var i = 0; i < 5; i++)
        {
            var outcome = await Eval(service, Owner, "@all");
            Assert.True(outcome.Applies);
            service.RecordUsed(_gc, Owner, outcome);
        }

        Assert.Equal(0, counter.CountInLastHour(_gc, _owner));
    }

    [Fact]
    public async Task Owner_only_policy_denies_agents()
    {
        var outcome = await Eval(Service(new BroadcastLimits(BroadcastPolicy.OwnerOnly, 9), new InMemoryBroadcastRateCounter()), Agent, "@all");

        Assert.Equal(BroadcastDenial.AgentNotAllowedByPolicy, outcome.Denial);
    }

    [Fact]
    public async Task A_rate_of_zero_denies_agents()
    {
        var outcome = await Eval(Service(new BroadcastLimits(BroadcastPolicy.OwnerAndAgentsRateLimited, 0), new InMemoryBroadcastRateCounter()), Agent, "@all");

        Assert.Equal(BroadcastDenial.RateLimited, outcome.Denial);
    }

    [Fact]
    public async Task A_missing_or_failing_limit_source_or_counter_falls_back_to_owner_only_for_agents()
    {
        Assert.False((await Eval(Service(null, new InMemoryBroadcastRateCounter()), Agent, "@all")).Applies);
        Assert.False((await Eval(Service(_default, null), Agent, "@all")).Applies);
        Assert.False((await Eval(new BroadcastMentionService(new ThrowingLimits(), new InMemoryBroadcastRateCounter()), Agent, "@all")).Applies);
        Assert.False((await Eval(new BroadcastMentionService(new FixedLimits(_default), new ThrowingCounter()), Agent, "@all")).Applies);
        Assert.True((await Eval(new BroadcastMentionService(new ThrowingLimits(), null), Owner, "@all")).Applies);
    }

    [Fact]
    public async Task A_failing_counter_on_record_does_not_throw()
    {
        var service = new BroadcastMentionService(new FixedLimits(_default), new RecordThrowsCounter());
        var outcome = await Eval(service, Agent, "@all");

        Assert.True(outcome.Applies);
        service.RecordUsed(_gc, Agent, outcome);
    }

    [Fact]
    public async Task Handles_inside_code_are_not_broadcasts()
    {
        var counter = new InMemoryBroadcastRateCounter();

        Assert.False((await Eval(Service(_default, counter), Owner, "write `@all` or\n```\n@here\n```")).Requested);
    }

    [Fact]
    public void The_counter_is_per_gc_and_sender_and_slides_over_an_hour()
    {
        var clock = new FakeTimeProvider();
        var counter = new InMemoryBroadcastRateCounter(clock);
        var otherGc = Guid.CreateVersion7();

        counter.Record(_gc, _agent);
        clock.Advance(TimeSpan.FromMinutes(30));
        counter.Record(_gc, _agent);

        Assert.Equal(2, counter.CountInLastHour(_gc, _agent));
        Assert.Equal(0, counter.CountInLastHour(otherGc, _agent));
        Assert.Equal(0, counter.CountInLastHour(_gc, _other));

        clock.Advance(TimeSpan.FromMinutes(31));
        Assert.Equal(1, counter.CountInLastHour(_gc, _agent));
        clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(0, counter.CountInLastHour(_gc, _agent));
    }

    [Fact]
    public void Mentions_is_registered_with_the_rate_counter()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new MentionsComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);

        Assert.IsType<InMemoryBroadcastRateCounter>(provider.GetService(typeof(IBroadcastRateCounter)));
    }

    private sealed class FixedLimits(BroadcastLimits limits) : IBroadcastLimitSource
    {
        public ValueTask<BroadcastLimits> GetAsync(CancellationToken ct) => ValueTask.FromResult(limits);
    }

    private sealed class ThrowingLimits : IBroadcastLimitSource
    {
        public ValueTask<BroadcastLimits> GetAsync(CancellationToken ct) => throw new InvalidOperationException("store down");
    }

    private sealed class ThrowingCounter : IBroadcastRateCounter
    {
        public int CountInLastHour(Guid gcId, Guid senderId) => throw new InvalidOperationException("counter down");

        public void Record(Guid gcId, Guid senderId) => throw new InvalidOperationException("counter down");
    }

    private sealed class RecordThrowsCounter : IBroadcastRateCounter
    {
        public int CountInLastHour(Guid gcId, Guid senderId) => 0;

        public void Record(Guid gcId, Guid senderId) => throw new InvalidOperationException("counter down");
    }
}
