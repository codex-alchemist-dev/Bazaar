using System.Collections.Immutable;
using System.Net;
using Bazaar.Degradation;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.VmEgress.Proxy;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress.Tests;

/// <summary>With no database, VmEgress denies all egress (owner, 2026-12-06; doc 16).</summary>
public class UnavailableEgressAllowlistStoreTests
{
    private sealed class Parts : IDegradedParts
    {
        public List<string> Names { get; } = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => Names.Add(moduleId + ":" + part);

        public IReadOnlyList<DegradedPart> Snapshot() => [];
    }

    private static ServiceProvider Build(Parts? parts = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new CapturingAuditLog());
        if (parts is not null)
        {
            services.AddSingleton<IDegradedParts>(parts);
        }

        services.AddBazaarVmEgress(b => b.DefaultAllowlist.Add("api.github.com"));
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task The_default_store_is_the_unavailable_one_and_resolving_it_reports_the_degraded_part()
    {
        var parts = new Parts();
        await using var sp = Build(parts);

        var store = Assert.IsType<UnavailableEgressAllowlistStore>(sp.GetRequiredService<IEgressAllowlistStore>());

        Assert.Contains("vm-egress:allowlist-store", parts.Names);
        Assert.Equal("vm-egress:allowlist-store", store.Part.Name);
    }

    [Fact]
    public async Task Resolving_without_a_health_sink_does_not_throw()
    {
        await using var sp = Build();

        Assert.NotNull(sp.GetRequiredService<IEgressPolicy>());
    }

    [Fact]
    public async Task Reads_approve_nothing_and_every_write_is_refused()
    {
        await using var sp = Build();
        var store = sp.GetRequiredService<IEgressAllowlistStore>();
        var ct = TestContext.Current.CancellationToken;

        Assert.Null(await store.GetAsync("a1", ct));
        Assert.True(await store.IsBlockedAsync("a1", ct));
        Assert.False(await store.TryReleaseBlockAsync("a1", await store.GetBlockEpochAsync("a1", ct), ct));
        await store.BlockAsync("a1", ct);
        await Assert.ThrowsAsync<PartUnavailableException>(() =>
            store.SaveAsync("a1", new EgressRules(ImmutableArray.Create("x.example"), IPAddress.Loopback, 0), ct));
        Assert.Null(await store.GetAsync("a1", ct));
    }

    [Fact]
    public async Task The_policy_denies_every_destination_and_opens_nothing()
    {
        await using var sp = Build();
        var enforcer = new RecordingEgressEnforcer();
        var policy = new EgressPolicyService(
            sp.GetRequiredService<IEgressAllowlistStore>(),
            enforcer,
            sp.GetRequiredService<IEgressProxyHost>(),
            sp.GetRequiredService<IEgressApprovalGate>(),
            sp.GetRequiredService<EgressAuditor>(),
            sp.GetRequiredService<VmEgressOptions>());
        var ct = TestContext.Current.CancellationToken;

        var seeded = await policy.InitialiseAsync("a1", IPAddress.Loopback, 0, ct);
        var applied = await policy.ApplyAsync("a1", new EgressRules(ImmutableArray.Create("api.github.com"), IPAddress.Loopback, 0), ct);
        var released = await policy.ReleaseBlockAsync("a1", ct);

        Assert.Equal(EgressApplyOutcome.Blocked, seeded.Outcome);
        Assert.Equal(EgressApplyOutcome.Blocked, applied.Outcome);
        Assert.Equal(EgressApplyOutcome.Blocked, released.Outcome);
        Assert.Empty(enforcer.Calls);
        Assert.Null(sp.GetRequiredService<EgressProxyHost>().Get("a1"));
        await policy.BlockAllAsync("a1", ct);
    }
}
