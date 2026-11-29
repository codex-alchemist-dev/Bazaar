using Bazaar.Server.VmEgress.Enforcers;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress.HyperV.Tests;

public sealed class LookupEgressTargetHyperVTests
{
    private sealed class Lookup(params AgentVmInfo[] vms) : IAgentVmLookup
    {
        public ValueTask<IReadOnlyList<AgentVmInfo>> ListAsync(Guid agentId, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<AgentVmInfo>>(vms);
    }

    private static AgentVmInfo Vm(string? name) => new(Guid.NewGuid(), GuestOs.Linux, name, false, null);

    [Fact]
    public void The_enforcer_needs_an_explicit_resolver_and_stays_unavailable_with_only_the_lookup()
    {
        // Enforcement turns on only when the host supplies IEgressTargetResolver (doc 16 WP9). The VM store alone leaves it unavailable.
        var explicitResolver = new ServiceCollection();
        explicitResolver.AddSingleton<IAgentVmLookup>(new Lookup(Vm("bazaar-a")));
        explicitResolver.AddSingleton<IEgressTargetResolver>(sp => new LookupEgressTargetResolver(sp.GetRequiredService<IAgentVmLookup>()));
        explicitResolver.AddBazaarVmEgressHyperV();
        var lookupOnly = new ServiceCollection();
        lookupOnly.AddSingleton<IAgentVmLookup>(new Lookup(Vm("bazaar-a")));
        lookupOnly.AddBazaarVmEgressHyperV();

        using var a = explicitResolver.BuildServiceProvider();
        using var b = lookupOnly.BuildServiceProvider();

        Assert.IsType<HyperVEgressEnforcer>(a.GetRequiredService<IEgressEnforcer>());
        Assert.IsType<UnavailableEgressEnforcer>(b.GetRequiredService<IEgressEnforcer>());
    }
}
