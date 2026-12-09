namespace Bazaar.Server.OriginSets.Tests;

public class AuditedWriteSetFeedTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class Audits(params SiteWriteAudit[] items) : ISiteWriteAuditSource
    {
        public ValueTask<IReadOnlyList<SiteWriteAudit>> GetAsync(string registrableDomain, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<SiteWriteAudit>>(items);
    }

    private sealed class Tiers(Dictionary<string, int> map) : IAgentTierSource
    {
        public ValueTask<int?> GetTierAsync(string agentId, CancellationToken cancellationToken) => ValueTask.FromResult(map.TryGetValue(agentId, out var t) ? (int?)t : null);
    }

    private sealed class Egress(bool allowed) : IEgressAllowlistCheck
    {
        public ValueTask<bool> AllowsAsync(string agentId, string registrableDomain, CancellationToken cancellationToken) => ValueTask.FromResult(allowed);
    }

    private static readonly Dictionary<string, int> _tiers = new() { ["junior"] = 1, ["peer"] = 1, ["lead1"] = 5, ["lead2"] = 5 };

    private static SiteWriteAudit By(string who, bool ok = true, bool untainted = true, int ageHours = 1) =>
        new("shop.example.com", who, false, ok, untainted, _now.AddHours(-ageHours));

    private static (AuditedWriteSetFeed Feed, LiveSessionOriginSetStore Store) Build(ISiteWriteAuditSource? audits, bool egress = true, WriteAuditOptions? options = null, IAgentTierSource? tiers = null)
    {
        var store = new LiveSessionOriginSetStore();
        return (new AuditedWriteSetFeed(store, new SimpleRegistrableDomainResolver(), audits, tiers ?? new Tiers(_tiers), new Egress(egress), options ?? new WriteAuditOptions(), new Clock()), store);
    }

    private static WriteSetRequest Req => new("s1", "junior", "shop.example.com");

    [Fact]
    public async Task Two_higher_tier_untainted_approvals_add_the_registrable_domain()
    {
        var (feed, store) = Build(new Audits(By("lead1"), By("lead2")));
        var r = await feed.TryAddAsync(Req, TestContext.Current.CancellationToken);
        Assert.Equal(new WriteSetResult(true, "added"), r);
        Assert.Contains("example.com", store.GetSets("s1").Write);
    }

    [Fact]
    public async Task One_approval_is_not_enough_by_default_but_is_when_the_operator_sets_one()
    {
        Assert.Equal("not_enough_audits", (await Build(new Audits(By("lead1"))).Feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Reason);
        Assert.True((await Build(new Audits(By("lead1")), options: new WriteAuditOptions(1)).Feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Added);
    }

    [Fact]
    public async Task A_quorum_below_one_is_raised_to_one()
    {
        var (feed, _) = Build(new Audits(), options: new WriteAuditOptions(0));
        Assert.Equal("not_enough_audits", (await feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Reason);
    }

    [Fact]
    public async Task Equal_or_lower_tier_the_requester_itself_tainted_and_old_audits_do_not_count()
    {
        var audits = new Audits(By("peer"), By("junior"), By("lead1", untainted: false), By("lead2", ageHours: 24 * 8), By("unknown"));
        Assert.Equal("not_enough_audits", (await Build(audits, options: new WriteAuditOptions(1)).Feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Reason);
    }

    [Fact]
    public async Task The_same_auditor_twice_counts_once()
    {
        Assert.Equal("not_enough_audits", (await Build(new Audits(By("lead1"), By("lead1"))).Feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Reason);
    }

    [Fact]
    public async Task One_qualifying_refusal_vetoes_whatever_else_approved()
    {
        var (feed, store) = Build(new Audits(By("lead1"), By("lead2", ok: false)), options: new WriteAuditOptions(1));
        Assert.Equal("vetoed", (await feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Reason);
        Assert.Empty(store.GetSets("s1").Write);
    }

    [Fact]
    public async Task A_refusal_from_a_lower_tier_agent_is_ignored()
    {
        var (feed, _) = Build(new Audits(By("peer", ok: false), By("lead1"), By("lead2")));
        Assert.True((await feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Added);
    }

    [Fact]
    public async Task An_owner_approval_alone_is_enough_and_an_owner_refusal_vetoes()
    {
        var ok = new SiteWriteAudit("example.com", null, true, true, true, _now.AddHours(-1));
        Assert.True((await Build(new Audits(ok)).Feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Added);
        var no = ok with { Approved = false };
        Assert.Equal("vetoed", (await Build(new Audits(ok, no, By("lead1"), By("lead2"))).Feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Reason);
    }

    [Fact]
    public async Task A_domain_egress_does_not_allow_is_never_added_even_with_every_audit()
    {
        var (feed, store) = Build(new Audits(By("lead1"), By("lead2")), egress: false);
        Assert.Equal("egress_not_allowed", (await feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Reason);
        Assert.Empty(store.GetSets("s1").Write);
    }

    [Fact]
    public async Task Missing_ports_an_unknown_requester_or_a_throwing_source_fail_closed()
    {
        Assert.Equal("audit_unavailable", (await Build(null).Feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Reason);
        Assert.Equal("unknown_requester", (await Build(new Audits(By("lead1"), By("lead2")), tiers: new Tiers([])).Feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Reason);
        Assert.Equal("audit_unavailable", (await Build(new Throwing()).Feed.TryAddAsync(Req, TestContext.Current.CancellationToken)).Reason);
    }

    private sealed class Throwing : ISiteWriteAuditSource
    {
        public ValueTask<IReadOnlyList<SiteWriteAudit>> GetAsync(string registrableDomain, CancellationToken cancellationToken) => throw new InvalidOperationException("down");
    }
}
