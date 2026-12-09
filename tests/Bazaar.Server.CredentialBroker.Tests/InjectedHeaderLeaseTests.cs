using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker.Tests;

public sealed class InjectedHeaderLeaseTests
{
    private static BrokerHarness Harness()
    {
        var h = new BrokerHarness();
        h.Grants.Grants[(BrokerHarness.Agent, "api")] = new AgentGrant(CredentialKind.ProviderKey, 0, [], new Dictionary<string, string>());
        h.Directory.Add(BrokerHarness.Agent, "api", new CredentialId(Guid.NewGuid()));
        return h;
    }

    private static BrokerLeaseRequest Header(string service = "api", string shape = "bearer", string name = "", string hosts = "api.example.com", string agent = BrokerHarness.Agent) =>
        new(agent, service, "call the api", null, BrokerLeaseKind.InjectedHeader, [],
            new Dictionary<string, string> { ["shape"] = shape, ["name"] = name, ["hosts"] = hosts });

    [Theory]
    [InlineData("bearer", "")]
    [InlineData("basic", "")]
    [InlineData("api_key", "X-Api-Key")]
    public async Task A_header_lease_is_a_reference_with_no_secret_and_decodes_back(string shape, string name)
    {
        var h = Harness();

        var granted = await h.GrantAsync(Header(shape: shape, name: name, hosts: "api.example.com,cdn.example.com"));

        Assert.Null(granted.Token);
        Assert.StartsWith("api.example.com", granted.Lease.Target[(granted.Lease.Target.IndexOf('|', granted.Lease.Target.IndexOf('|') + 1) + 1)..], StringComparison.Ordinal);
        var decoded = InjectedHeaderLease.TryDecode(granted.Lease.Target, out var leaseId);
        Assert.NotNull(decoded);
        Assert.Equal(shape, decoded.Shape);
        Assert.Equal(["api.example.com", "cdn.example.com"], decoded.Hosts);
        Assert.Equal(granted.Lease.Id.Value.ToString("N"), leaseId);
        Assert.DoesNotContain("secret", granted.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("query", "", "api.example.com")]
    [InlineData("bearer", "", "")]
    [InlineData("bearer", "", "*.example.com")]
    [InlineData("bearer", "", "10.0.0.1")]
    [InlineData("bearer", "", "API.example.com")]
    [InlineData("bearer", "", "api.example.com:8080")]
    [InlineData("bearer", "X-Name", "api.example.com")]
    [InlineData("api_key", "", "api.example.com")]
    [InlineData("api_key", "Host", "api.example.com")]
    [InlineData("api_key", "X-A\r\nB", "api.example.com")]
    [InlineData("cookie", "a;b", "api.example.com")]
    public async Task A_malformed_shape_name_or_host_set_is_refused(string shape, string name, string hosts)
    {
        var h = Harness();

        var refused = Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Header(shape: shape, name: name, hosts: hosts)));

        Assert.Equal(BrokerRefusal.Malformed, refused.Reason);
        Assert.Empty(h.Leases.Leases);
    }

    [Fact]
    public async Task More_than_eight_hosts_are_refused()
    {
        var h = Harness();
        var hosts = string.Join(',', Enumerable.Range(0, 9).Select(i => $"h{i}.example.com"));

        Assert.Equal(BrokerRefusal.Malformed, Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Header(hosts: hosts))).Reason);
    }

    [Fact]
    public async Task An_owner_class_credential_is_never_injectable()
    {
        var h = Harness();

        var refused = Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Header(service: "owner-merge")));

        Assert.Equal(BrokerRefusal.OwnerClassCredential, refused.Reason);
        Assert.Empty(h.Leases.Leases);
    }

    [Fact]
    public async Task A_hard_tainted_session_gets_no_injection_lease()
    {
        var h = Harness();
        h.State.HardTainted.Add(BrokerHarness.Agent);

        var refused = Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Header()));

        Assert.Equal(BrokerRefusal.AgentRestricted, refused.Reason);
        Assert.Empty(h.Leases.Leases);
    }

    [Fact]
    public async Task A_cookie_grant_cannot_back_a_bearer_lease_and_a_key_grant_cannot_back_a_cookie_lease()
    {
        var h = Harness();

        // "site" is a cookie grant; "api" is a provider key.
        Assert.Equal(BrokerRefusal.ExceedsGrant, Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Header(service: "site"))).Reason);
        Assert.Equal(BrokerRefusal.ExceedsGrant, Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(Header(shape: "cookie", name: "sid"))).Reason);
        Assert.IsType<LeaseGranted>(await h.Broker.LeaseAsync(Header(service: "site", shape: "cookie", name: "sid")));
    }

    [Fact]
    public async Task A_repository_on_an_injection_lease_is_refused()
    {
        var h = Harness();

        var request = Header() with { Repositories = ["repo-one"] };

        Assert.Equal(BrokerRefusal.Malformed, Assert.IsType<LeaseRefused>(await h.Broker.LeaseAsync(request)).Reason);
    }
}
