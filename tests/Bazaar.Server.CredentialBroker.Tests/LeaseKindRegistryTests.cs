using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker.Tests;

public sealed class LeaseKindRegistryTests
{
    private static readonly BrokerLeaseKind _fake = new("FakeKind");

    private sealed class FakeHandler(BrokerLeaseKind? kind = null, string prefix = "fake:") : IBrokerLeaseKindHandler
    {
        public BrokerLeaseKind Kind { get; } = kind ?? _fake;
        public string ScopePrefix { get; } = prefix;
        public BrokerKindRefusal? ValidateRequest(BrokerLeaseRequest request) => null;
        public BrokerKindRefusal? ValidateAgainstGrant(BrokerLeaseRequest request, AgentGrant grant) =>
            grant.CredentialKind == CredentialKind.Cookie ? null : new(BrokerRefusal.ExceedsGrant, "not a cookie grant");
        public Task<BrokerMintResult> MintAsync(BrokerMintContext context, CancellationToken ct = default) =>
            Task.FromResult(new BrokerMintResult("thing-" + context.Request.Purpose, null, null));
    }

    private static BrokerLeaseRequest Fake(string service = "site", string agent = BrokerHarness.Agent, TimeSpan? ttl = null) =>
        new(agent, service, "one", ttl, _fake, [], new Dictionary<string, string>());

    [Fact]
    public async Task The_default_async_check_runs_the_synchronous_one()
    {
        IBrokerLeaseKindHandler handler = new FakeHandler();

        Assert.Null(await handler.ValidateAgainstGrantAsync(Fake(), new AgentGrant(CredentialKind.Cookie, 0, [], new Dictionary<string, string>())));
        var refused = await handler.ValidateAgainstGrantAsync(Fake(), new AgentGrant(CredentialKind.OAuth, 0, [], new Dictionary<string, string>()));
        Assert.Equal(BrokerRefusal.ExceedsGrant, refused!.Reason);
    }

    [Fact]
    public async Task Unregistered_kind_is_refused_unavailable_with_a_fixed_detail()
    {
        var h = new BrokerHarness();

        var refused = Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Fake()));

        Assert.Equal(BrokerRefusal.Unavailable, refused.Reason);
        Assert.Equal("no handler is registered for this lease kind", refused.Detail);
        Assert.Empty(h.Leases.Leases);
    }

    [Fact]
    public async Task Default_kind_value_is_refused_not_thrown()
    {
        var h = new BrokerHarness();
        var request = Fake() with { Kind = default };

        Assert.Equal(BrokerRefusal.Unavailable, Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(request)).Reason);
    }

    [Fact]
    public void Duplicate_handler_ids_are_a_start_up_error()
    {
        Assert.Throws<InvalidOperationException>(() => new BrokerHarness(extraHandlers: [new FakeHandler(), new FakeHandler(prefix: "other:")]));
        Assert.Throws<InvalidOperationException>(() => new BrokerHarness(extraHandlers: [new FakeHandler(BrokerLeaseKind.InjectedCookie, "x:")]));
    }

    [Fact]
    public void Overlapping_scope_prefixes_are_a_start_up_error()
    {
        Assert.Throws<InvalidOperationException>(() => new BrokerHarness(extraHandlers: [new FakeHandler(prefix: "cookie-ref:sub")]));
    }

    [Fact]
    public async Task Third_handler_can_issue_and_check_decodes_it()
    {
        var h = new BrokerHarness(extraHandlers: [new FakeHandler()]);

        var granted = Assert.IsType<LeaseGranted>(await h.Broker.LeaseAsync(Fake()));
        var check = await h.Broker.CheckAsync(BrokerHarness.Agent, granted.Lease.Id);

        Assert.Equal(_fake, granted.Lease.Kind);
        Assert.Equal("thing-one", granted.Lease.Target);
        Assert.True(check.IsValid);
        Assert.Equal(_fake, check.Lease!.Kind);
        Assert.Equal("thing-one", check.Lease.Target);
        Assert.Contains(h.Audit.Entries, e => e.Payload.Contains("FakeKind", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Built_kinds_still_decode_beside_a_third_handler()
    {
        var h = new BrokerHarness(extraHandlers: [new FakeHandler()]);

        var gh = await h.GrantAsync();
        var check = await h.Broker.CheckAsync(BrokerHarness.Agent, gh.Lease.Id);

        Assert.Equal(BrokerLeaseKind.GitHubRepositoryToken, check.Lease!.Kind);
        Assert.Equal("GitHubRepositoryToken", check.Lease.Kind.ToString());
    }

    [Fact]
    public async Task Cross_kind_checks_apply_to_a_third_handler()
    {
        var h = new BrokerHarness(extraHandlers: [new FakeHandler()]);

        var tooLong = Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Fake(ttl: TimeSpan.FromDays(30))));
        Assert.Equal(BrokerRefusal.TtlAboveCeiling, tooLong.Reason);

        var owner = Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Fake(service: "owner-merge")));
        Assert.Equal(BrokerRefusal.OwnerClassCredential, owner.Reason);

        var noGrant = Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Fake(service: "gitlab")));
        Assert.Equal(BrokerRefusal.NoGrant, noGrant.Reason);

        var wrongGrant = Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Fake(service: "github")));
        Assert.Equal(BrokerRefusal.ExceedsGrant, wrongGrant.Reason);

        var granted = Assert.IsType<LeaseGranted>(await h.Broker.LeaseAsync(Fake()));
        Assert.False((await h.Broker.CheckAsync(BrokerHarness.Other, granted.Lease.Id)).IsValid);

        await h.Broker.RevokeLeaseAsync(BrokerHarness.Agent, granted.Lease.Id, "test");
        Assert.Equal(BrokerRefusal.NotActive, (await h.Broker.CheckAsync(BrokerHarness.Agent, granted.Lease.Id)).Refusal);

        h.Kill.Frozen.Add(BrokerHarness.Agent);
        Assert.Equal(BrokerRefusal.KillSwitch, Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Fake())).Reason);
    }
}
