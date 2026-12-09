using Bazaar.Secrets;
using Bazaar.Server.CredentialBroker;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.Leases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.VmEgress.CredentialInjection.Tests;

public sealed class LeaseInjectionCredentialSourceTests
{
    private const string _agent = "agent-a";
    private const string _value = "tok-123";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
    private readonly InMemoryCredentialLeaseStore _leases;
    private readonly FakeBroker _broker = new();
    private readonly FakeSecrets _secrets = new();
    private readonly FixedTaint _taint = new();

    public LeaseInjectionCredentialSourceTests() => _leases = new InMemoryCredentialLeaseStore(_time);

    private LeaseInjectionCredentialSource Source(bool leases = true, bool broker = true, bool secrets = true, bool taint = true) =>
        new(() => leases ? _leases : null, () => broker ? _broker : null, () => secrets ? _secrets : null, () => taint ? _taint : null, _time);

    private async Task<(LeaseId Lease, CredentialId Cred)> IssueAsync(string shape = "bearer", string name = "", string hosts = "api.example.com", string agent = _agent, string? secret = _value, TimeSpan? ttl = null)
    {
        var lease = new LeaseId(Guid.NewGuid());
        var cred = new CredentialId(Guid.NewGuid());
        var spec = InjectedHeaderLease.TryFromPermissions(new Dictionary<string, string> { ["shape"] = shape, ["name"] = name, ["hosts"] = hosts }, out _)!;
        await _leases.IssueAsync(lease, agent, cred, "header-ref:" + spec.Encode("api", lease.Value.ToString("N")), _time.GetUtcNow() + (ttl ?? TimeSpan.FromMinutes(5)), null);
        if (secret is not null)
        {
            _secrets.Values[(agent, LeaseInjectionCredentialSource.NameFor(cred).Value)] = secret;
        }

        return (lease, cred);
    }

    [Fact]
    public async Task An_active_lease_gives_the_value_with_shape_name_and_hosts()
    {
        var (lease, _) = await IssueAsync("api_key", "X-Key", "a.example.com,b.example.com");

        var got = Assert.Single(await Source().GetInjectionsAsync(_agent, CancellationToken.None));

        Assert.Equal(InjectionShape.ApiKeyHeader, got.Shape);
        Assert.Equal("X-Key", got.Name);
        Assert.Equal(["a.example.com", "b.example.com"], got.Hosts);
        Assert.Equal(_value, got.Value);
        Assert.Equal(lease.Value.ToString("N"), got.LeaseId);
        Assert.DoesNotContain(_value, got.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_secret_is_read_as_the_injection_component_for_the_injection_purpose_in_the_agents_scope()
    {
        await IssueAsync();

        await Source().GetInjectionsAsync(_agent, CancellationToken.None);

        var read = Assert.Single(_secrets.Reads);
        Assert.Equal(LeaseInjectionCredentialSource.Component, read.Component);
        Assert.Equal("egress.inject", read.Purpose);
        Assert.Equal("agent:" + _agent, read.Scope);
    }

    [Fact]
    public async Task Another_agents_lease_is_never_returned()
    {
        await IssueAsync(agent: "agent-b");

        Assert.Empty(await Source().GetInjectionsAsync(_agent, CancellationToken.None));
        Assert.Empty(_secrets.Reads);
    }

    [Fact]
    public async Task An_expired_lease_gives_nothing_and_reads_no_secret()
    {
        await IssueAsync(ttl: TimeSpan.FromMinutes(1));
        _time.Advance(TimeSpan.FromMinutes(2));

        Assert.Empty(await Source().GetInjectionsAsync(_agent, CancellationToken.None));
        Assert.Empty(_secrets.Reads);
    }

    [Fact]
    public async Task A_lease_the_broker_no_longer_vouches_for_gives_nothing_and_reads_no_secret()
    {
        var (lease, _) = await IssueAsync();
        _broker.Revoked.Add(lease);

        Assert.Empty(await Source().GetInjectionsAsync(_agent, CancellationToken.None));
        Assert.Empty(_secrets.Reads);
    }

    [Fact]
    public async Task Hard_taint_gives_nothing_and_reads_no_secret()
    {
        await IssueAsync();
        _taint.Hard = true;

        Assert.Empty(await Source().GetInjectionsAsync(_agent, CancellationToken.None));
        Assert.Empty(_secrets.Reads);
    }

    [Fact]
    public async Task A_taint_reader_that_fails_refuses()
    {
        await IssueAsync();
        _taint.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Source().GetInjectionsAsync(_agent, CancellationToken.None));
    }

    [Fact]
    public async Task A_missing_secret_or_a_failing_store_refuses_rather_than_going_bare()
    {
        await IssueAsync(secret: null);

        await Assert.ThrowsAsync<SecretNotFoundException>(async () => await Source().GetInjectionsAsync(_agent, CancellationToken.None));
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task A_live_lease_with_a_missing_part_refuses(bool broker, bool secrets, bool taint)
    {
        await IssueAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Source(broker: broker, secrets: secrets, taint: taint).GetInjectionsAsync(_agent, CancellationToken.None));
    }

    [Fact]
    public async Task With_no_injection_lease_every_part_may_be_missing_and_the_answer_is_empty()
    {
        Assert.Empty(await Source(broker: false, secrets: false, taint: false).GetInjectionsAsync(_agent, CancellationToken.None));
        Assert.Empty(await Source(leases: false).GetInjectionsAsync(_agent, CancellationToken.None));
    }

    [Fact]
    public async Task Other_lease_scopes_are_ignored()
    {
        await _leases.IssueAsync(new LeaseId(Guid.NewGuid()), _agent, new CredentialId(Guid.NewGuid()), "cookie-ref:site/abc", _time.GetUtcNow() + TimeSpan.FromMinutes(5), null, TestContext.Current.CancellationToken);
        await _leases.IssueAsync(new LeaseId(Guid.NewGuid()), _agent, new CredentialId(Guid.NewGuid()), "header-ref:garbage", _time.GetUtcNow() + TimeSpan.FromMinutes(5), null, TestContext.Current.CancellationToken);

        Assert.Empty(await Source().GetInjectionsAsync(_agent, CancellationToken.None));
    }

    [Fact]
    public async Task End_to_end_through_the_filter_the_upstream_header_carries_the_value_only_for_the_leased_host()
    {
        await IssueAsync("bearer", "", "api.example.com");
        var filter = new CredentialInjectionFilter(new EgressAuditor(new NullAudit(), new VmEgressOptions(), TimeProvider.System), Source());
        var hit = new ProxyRequestContext(_agent, "api.example.com", 80, "GET", "/", [new("Authorization", "Bearer guess")]);
        var miss = new ProxyRequestContext(_agent, "evil.test", 80, "GET", "/", [new("Authorization", "Bearer guess")]);

        await filter.FilterAsync(hit, CancellationToken.None);
        await filter.FilterAsync(miss, CancellationToken.None);

        Assert.Equal("Bearer " + _value, Assert.Single(hit.Headers).Value);
        Assert.Equal("Bearer guess", Assert.Single(miss.Headers).Value);
    }

    [Fact]
    public async Task The_secret_grant_allows_exactly_the_injection_read_and_defers_everything_else()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISecretPolicy>(new RecordingPolicy());
        services.AddBazaarVmEgressCredentialInjection();
        using var sp = services.BuildServiceProvider();
        var policy = sp.GetRequiredService<ISecretPolicy>();
        var scope = SecretScope.ForAgent(new AgentId(_agent));
        var good = new SecretName("credential." + new string('a', 32));
        var purpose = new SecretPurpose("egress.inject");

        Assert.True(await policy.AllowsAsync(LeaseInjectionCredentialSource.Component, scope, good, purpose, CancellationToken.None));
        Assert.False(await policy.AllowsAsync("other", scope, good, purpose, CancellationToken.None));
        Assert.False(await policy.AllowsAsync(LeaseInjectionCredentialSource.Component, scope, good, new SecretPurpose("other.purpose"), CancellationToken.None));
        Assert.False(await policy.AllowsAsync(LeaseInjectionCredentialSource.Component, SecretScope.Installation, good, purpose, CancellationToken.None));
        Assert.False(await policy.AllowsAsync(LeaseInjectionCredentialSource.Component, scope, new SecretName("gateway.key"), purpose, CancellationToken.None));
        Assert.False(await policy.AllowsAsync(LeaseInjectionCredentialSource.Component, scope, new SecretName("credential." + new string('g', 32)), purpose, CancellationToken.None));
    }

    [Fact]
    public async Task At_ten_times_the_connection_cap_concurrent_lookups_each_get_the_right_value()
    {
        await IssueAsync();
        var source = Source();

        var all = await Task.WhenAll(Enumerable.Range(0, 640).Select(_ => Task.Run(async () => await source.GetInjectionsAsync(_agent, CancellationToken.None))));

        Assert.All(all, r => Assert.Equal(_value, Assert.Single(r).Value));
    }

    [Fact]
    public async Task A_host_scoped_lookup_reads_only_the_secrets_whose_host_set_names_the_host()
    {
        var (lease, _) = await IssueAsync(hosts: "api.example.com");
        await IssueAsync(hosts: "other.example.com");
        await IssueAsync(hosts: "third.example.com");

        var got = Assert.Single(await Source().GetInjectionsForHostAsync(_agent, "api.example.com", CancellationToken.None));

        Assert.Equal(lease.Value.ToString("N"), got.LeaseId);
        Assert.Single(_secrets.Reads);
        Assert.Empty(await Source().GetInjectionsForHostAsync(_agent, "nothing.example.com", CancellationToken.None));
        Assert.Single(_secrets.Reads);
    }

    [Fact]
    public async Task Finding_the_lease_id_reads_no_secret_and_is_null_for_an_unnamed_host()
    {
        var (lease, _) = await IssueAsync(hosts: "api.example.com");

        Assert.Equal(lease.Value.ToString("N"), await Source().FindLeaseIdAsync(_agent, "api.example.com", CancellationToken.None));
        Assert.Null(await Source().FindLeaseIdAsync(_agent, "evil.test", CancellationToken.None));
        Assert.Null(await Source().FindLeaseIdAsync("agent-b", "api.example.com", CancellationToken.None));
        Assert.Empty(_secrets.Reads);
    }

    [Fact]
    public async Task At_ten_times_the_cap_unrelated_hosts_cause_no_secret_reads_at_all()
    {
        await IssueAsync(hosts: "api.example.com");
        var source = Source();

        var all = await Task.WhenAll(Enumerable.Range(0, 640).Select(i => Task.Run(async () => await source.GetInjectionsForHostAsync(_agent, $"h{i}.example.org", CancellationToken.None))));

        Assert.All(all, Assert.Empty);
        Assert.Empty(_secrets.Reads);
    }

    [Fact]
    public async Task Building_the_source_from_the_container_resolves_no_other_part_until_it_is_used()
    {
        var services = new ServiceCollection();
        var resolved = new List<string>();
        services.AddSingleton<ICredentialBroker>(_ =>
        {
            resolved.Add("broker");
            return _broker;
        });
        services.AddSingleton<ISecretStore>(_ =>
        {
            resolved.Add("secrets");
            return _secrets;
        });
        services.AddBazaarVmEgressCredentialInjection();
        using var sp = services.BuildServiceProvider();

        var source = sp.GetRequiredService<IProxyCredentialSource>();

        Assert.Empty(resolved);
        Assert.Empty(await source.GetInjectionsAsync(_agent, CancellationToken.None));
    }

    private sealed class RecordingPolicy : ISecretPolicy
    {
        public Task<bool> AllowsAsync(string component, SecretScope scope, SecretName? name, SecretPurpose purpose, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class NullAudit : Bazaar.Server.Security.Audit.IAuditLog
    {
        public Task AppendAsync(Bazaar.Server.Security.Audit.AuditEntry e, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedTaint : IEgressRequestTaintSource
    {
        public bool Hard { get; set; }

        public bool Fail { get; set; }

        public ValueTask<bool> IsHardTaintedAsync(string agentId, CancellationToken ct) =>
            Fail ? throw new InvalidOperationException("no reader") : ValueTask.FromResult(Hard);
    }

    private sealed class FakeBroker : ICredentialBroker
    {
        public HashSet<LeaseId> Revoked { get; } = [];

        public Task<LeaseCheck> CheckAsync(string agentId, LeaseId lease, CancellationToken ct = default) =>
            Task.FromResult(Revoked.Contains(lease) ? new LeaseCheck(null, BrokerRefusal.NotActive) : new LeaseCheck(new BrokerLease(lease, agentId, default, BrokerLeaseKind.InjectedHeader, "t", default, default), null));

        public Task<LeaseOutcome> LeaseAsync(BrokerLeaseRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task RevokeLeaseAsync(string agentId, LeaseId lease, string reason, CancellationToken ct = default) => throw new NotSupportedException();

        public Task RevokeAgentAsync(string agentId, string reason, CancellationToken ct = default) => throw new NotSupportedException();

        public Task RevokeSecretAsync(CredentialId credential, string reason, CancellationToken ct = default) => throw new NotSupportedException();

        public Task RevokeAllAsync(string reason, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeSecrets : ISecretStore
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(string Component, string Purpose, string Scope)> _reads = new();

        public Dictionary<(string _agent, string Name), string> Values { get; } = [];

        public IReadOnlyList<(string Component, string Purpose, string Scope)> Reads => [.. _reads];

        public Task<SecretValue> GetAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretPurpose purpose, CancellationToken ct)
        {
            _reads.Enqueue((((HostCaller)caller).Component, purpose.Value, scope.Key));
            return Values.TryGetValue((scope.Agent!.Value, name.Value), out var v)
                ? Task.FromResult(SecretValue.FromText(v))
                : throw new SecretNotFoundException("none");
        }

        public Task PutAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretValue value, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteAsync(SecretCaller caller, SecretScope scope, SecretName name, CancellationToken ct) => throw new NotSupportedException();

        public Task CryptoEraseAsync(SecretCaller caller, AgentId agent, CancellationToken ct) => throw new NotSupportedException();
    }
}
