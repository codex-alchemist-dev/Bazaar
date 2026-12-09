using System.Collections.Immutable;
using System.Net;
using Bazaar.Server.VmEgress.Proxy;
using Cdax.Settings;

namespace Bazaar.Server.VmEgress.Tests;

/// <summary>The approval tier an allowlist growth needs, read from <c>vm.egress.allowlist_change_approval</c> (tighten-only).</summary>
public class EgressApprovalTierSourceTests
{
    /// <summary>A settings store holding one value for the egress tier key, or failing every read.</summary>
    private sealed class FakeSettingStore : ISettingStore
    {
        public int Value { get; set; } = VmEgressOptions.ApprovalTierFloor;

        public bool Fail { get; set; }

        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("store unreachable");
            }

            return Task.FromResult((T)(object)Value);
        }

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, System.Text.Json.JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class TierGate : IEgressApprovalGate
    {
        public List<int> Tiers { get; } = [];

        public Task<EgressApprovalState> RequestGrowthAsync(string agentId, IReadOnlyList<string> additions, int tier, CancellationToken ct = default)
        {
            Tiers.Add(tier);
            return Task.FromResult(EgressApprovalState.Pending);
        }
    }

    [Fact]
    public async Task A_stored_tighter_value_applies()
    {
        var source = new StoreEgressApprovalTierSource(new FakeSettingStore { Value = 3 }, new VmEgressOptions());

        Assert.Equal(3, await source.GetApprovalTierAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_stored_looser_value_is_clamped_to_the_floor()
    {
        var source = new StoreEgressApprovalTierSource(new FakeSettingStore { Value = 1 }, new VmEgressOptions());

        Assert.Equal(VmEgressOptions.ApprovalTierFloor, await source.GetApprovalTierAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_stored_value_never_drops_below_the_configured_tier()
    {
        var options = new VmEgressOptions { AllowlistChangeApprovalTier = 3 };
        var source = new StoreEgressApprovalTierSource(new FakeSettingStore { Value = 2 }, options);

        Assert.Equal(3, await source.GetApprovalTierAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_store_failure_falls_back_to_the_configured_tier()
    {
        var options = new VmEgressOptions { AllowlistChangeApprovalTier = 3 };
        var source = new StoreEgressApprovalTierSource(new FakeSettingStore { Fail = true }, options);

        Assert.Equal(3, await source.GetApprovalTierAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_store_failure_with_the_shipped_options_gives_the_floor()
    {
        var source = new StoreEgressApprovalTierSource(new FakeSettingStore { Fail = true }, new VmEgressOptions());

        Assert.Equal(VmEgressOptions.ApprovalTierFloor, await source.GetApprovalTierAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Without_a_store_the_configured_tier_is_used()
    {
        var source = new OptionsEgressApprovalTierSource(new VmEgressOptions());

        Assert.Equal(VmEgressOptions.ApprovalTierFloor, await source.GetApprovalTierAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_policy_asks_the_gate_with_the_tier_current_at_each_request()
    {
        var ct = TestContext.Current.CancellationToken;
        var options = new VmEgressOptions { DefaultAllowlist = ["api.github.com"] };
        var settings = new FakeSettingStore { Value = 2 };
        var gate = new TierGate();
        var audit = new CapturingAuditLog();
        var auditor = new EgressAuditor(audit, options, TimeProvider.System);
        await using var host = new EgressProxyHost(options, auditor);
        var policy = new EgressPolicyService(
            new InMemoryEgressAllowlistStore(), new RecordingEgressEnforcer(), host, gate, auditor, options,
            new StoreEgressApprovalTierSource(settings, options));

        await policy.InitialiseAsync("a1", IPAddress.Loopback, 0, ct);
        var port = host.Get("a1")!.LocalEndPoint!.Port;
        var grow = new EgressRules(ImmutableArray.Create("api.github.com", "new.example"), IPAddress.Loopback, port);

        await policy.ApplyAsync("a1", grow, ct);
        settings.Value = 3;
        await policy.ApplyAsync("a1", grow, ct);

        Assert.Equal([2, 3], gate.Tiers);
    }
}
