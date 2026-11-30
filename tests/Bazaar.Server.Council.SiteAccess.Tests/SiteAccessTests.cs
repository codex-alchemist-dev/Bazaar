using Bazaar.Server.AccountApproval.Abstractions;
using Bazaar.Server.Council.Service;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Council.SiteAccess.Tests;

public sealed class SiteAccessTests
{
    private static readonly Guid _gc = Guid.Parse("a1b2c3d4-0000-4000-8000-000000000002");
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private static SiteTriage Triage(string domain = "Example.ORG") =>
        new(domain, ServiceTermsStatus.Verified, SiteScope.ReadOnly, "https://example.org/terms");

    [Fact]
    public async Task Open_builds_an_ordinary_approve_reject_motion_for_the_domain_and_stores_the_triage()
    {
        var council = new FakeCouncil();
        var store = new InMemorySiteTriageStore();
        var service = new SiteAllowlistMotionService(council, store);

        var voteId = await service.OpenAsync("agent-a", Triage(), _gc, _now.AddDays(1), null, CancellationToken.None);

        var opened = Assert.Single(council.Opened);
        Assert.Equal("site:example.org", opened.SubjectRef);
        Assert.Equal(VoteKind.ApproveReject, opened.Kind);
        Assert.Equal(MotionClass.Ordinary, opened.MotionClass);
        Assert.Null(opened.MembershipKind);
        Assert.Equal("example.org", (await store.FindAsync(voteId, CancellationToken.None))!.Domain);
    }

    [Fact]
    public async Task Open_refuses_a_blank_domain_and_an_empty_gc()
    {
        var service = new SiteAllowlistMotionService(new FakeCouncil(), new InMemorySiteTriageStore());
        await Assert.ThrowsAsync<ArgumentException>(() => service.OpenAsync("a", Triage(" "), _gc, _now, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => service.OpenAsync("a", Triage(), Guid.Empty, _now, null, CancellationToken.None));
    }

    [Fact]
    public async Task A_decided_site_vote_reaches_the_decider_with_the_tally()
    {
        var (sink, decider, store) = Make();
        var vote = Vote("site:example.org", counts: new() { ["yes"] = 3, ["no"] = 1 });
        await store.SaveAsync(vote.VoteId, Triage("example.org"), CancellationToken.None);

        await sink.PublishAsync(vote, CancellationToken.None);

        var call = Assert.Single(decider.Calls);
        Assert.Equal("example.org", call.Vote.Subject);
        Assert.Equal(SiteVoteResult.SiteAllowlistMotion, call.Vote.MotionKind);
        Assert.True(call.Vote.Finished);
        Assert.Equal((4, 3, 1, 0), (call.Vote.Eligible, call.Vote.Approve, call.Vote.Reject, call.Vote.Abstain));
        Assert.Equal(vote.VoteId.ToString("D"), call.Vote.VoteReference);
    }

    [Fact]
    public async Task Other_subjects_are_ignored()
    {
        var (sink, decider, _) = Make();
        await sink.PublishAsync(Vote("talent-analyst-v2"), CancellationToken.None);
        Assert.Empty(decider.Calls);
    }

    [Fact]
    public async Task A_vote_with_no_triage_or_another_domain_decides_nothing()
    {
        var (sink, decider, store) = Make();
        await sink.PublishAsync(Vote("site:example.org"), CancellationToken.None);
        var other = Vote("site:example.org");
        await store.SaveAsync(other.VoteId, Triage("other.net"), CancellationToken.None);
        await sink.PublishAsync(other, CancellationToken.None);
        Assert.Empty(decider.Calls);
    }

    [Fact]
    public async Task An_owner_resolved_vote_is_not_passed_on()
    {
        var (sink, decider, store) = Make();
        var vote = Vote("site:example.org", decidedBy: "owner");
        await store.SaveAsync(vote.VoteId, Triage("example.org"), CancellationToken.None);
        await sink.PublishAsync(vote, CancellationToken.None);
        Assert.Empty(decider.Calls);
    }

    [Fact]
    public async Task Without_a_decider_the_sink_decides_nothing_and_does_not_throw()
    {
        var store = new InMemorySiteTriageStore();
        var sink = new SiteAllowlistVoteSink(store);
        var vote = Vote("site:example.org");
        await store.SaveAsync(vote.VoteId, Triage("example.org"), CancellationToken.None);
        await sink.PublishAsync(vote, CancellationToken.None);
    }

    [Fact]
    public void The_component_registers_the_sink_and_resolves_without_the_policy_module()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ICouncilService>(new FakeCouncil());
        services.AddSingleton<ISiteTriageStore>(new InMemorySiteTriageStore());
        services.AddLogging();
        new CouncilSiteAccessComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<SiteAllowlistVoteSink>(Assert.Single(provider.GetServices<IDecidedVoteSink>()));
        Assert.NotNull(provider.GetRequiredService<SiteAllowlistMotionService>());
        Assert.Equal("council-site-access", CouncilSiteAccessComponent.ManifestDefinition.Id);
    }

    [Fact]
    public void The_motion_service_resolves_with_no_store_registered_and_the_graph_validates()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ICouncilService>(new FakeCouncil());
        services.AddLogging();
        new CouncilSiteAccessComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.NotNull(provider.GetRequiredService<SiteAllowlistMotionService>());
        Assert.IsType<InMemorySiteTriageStore>(provider.GetRequiredService<ISiteTriageStore>());
    }

    [Fact]
    public void The_sink_resolves_with_no_store_and_no_policy_module()
    {
        var services = new ServiceCollection();
        new CouncilSiteAccessComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<SiteAllowlistVoteSink>(Assert.Single(provider.GetServices<IDecidedVoteSink>()));
    }

    [Fact]
    public void The_postgres_provider_ships_its_migration_and_declares_a_provider_manifest()
    {
        var assembly = typeof(Postgres.PostgresSiteTriageStore).Assembly;
        Assert.Contains(assembly.GetManifestResourceNames(), name => name.EndsWith("0001_site_triage.sql", StringComparison.Ordinal));
        Assert.Equal(Cdax.Core.ComponentKind.Provider, Postgres.CouncilSiteAccessPostgresComponent.ManifestDefinition.Kind);
    }

    private static (SiteAllowlistVoteSink Sink, FakeDecider Decider, InMemorySiteTriageStore Store) Make()
    {
        var store = new InMemorySiteTriageStore();
        var decider = new FakeDecider();
        return (new SiteAllowlistVoteSink(store, decider), decider, store);
    }

    private static DecidedVote Vote(string subject, string decidedBy = "tally", Dictionary<string, int>? counts = null) =>
        new(Guid.NewGuid(), subject, "yes", decidedBy, counts ?? new() { ["yes"] = 4 }, 4, _now);

    private sealed class FakeDecider : ISiteAccessDecider
    {
        public List<(SiteTriage Triage, SiteVoteResult Vote)> Calls { get; } = [];

        public Task<SiteAccessDecision> DecideAsync(SiteTriage triage, SiteVoteResult vote, CancellationToken ct = default)
        {
            Calls.Add((triage, vote));
            return Task.FromResult(new SiteAccessDecision(triage.Domain, SiteAccessOutcome.Pending, DecisionRule.VoteNotFinished, vote.VoteReference, null));
        }
    }

    private sealed class FakeCouncil : ICouncilService
    {
        public List<MotionDraft> Opened { get; } = [];

        public Task<Guid> OpenAsync(string callerId, MotionDraft motion, CancellationToken ct)
        {
            Opened.Add(motion);
            return Task.FromResult(Guid.NewGuid());
        }

        public Task SubmitBallotAsync(Guid voteId, string voterId, Ballot ballot, CancellationToken ct) => throw new NotSupportedException();

        public Task ResolveEscalationAsync(Guid voteId, Guid ownerId, string optionChoice, string? reasoning, CancellationToken ct) => throw new NotSupportedException();

        public Task ProcessDeadlineAsync(Guid voteId, CancellationToken ct) => throw new NotSupportedException();

        public Task WithdrawAsync(Guid voteId, string actorId, CancellationToken ct) => throw new NotSupportedException();

        public Task RedriveDecisionAsync(Guid voteId, CancellationToken ct) => throw new NotSupportedException();
    }
}
