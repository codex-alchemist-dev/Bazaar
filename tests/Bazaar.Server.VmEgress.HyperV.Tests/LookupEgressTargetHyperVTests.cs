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
    public void The_enforcer_uses_the_lookup_when_no_resolver_is_registered_and_stays_unavailable_without_either()
    {
        var withLookup = new ServiceCollection();
        withLookup.AddSingleton<IAgentVmLookup>(new Lookup(Vm("bazaar-a")));
        withLookup.AddBazaarVmEgressHyperV();
        var neither = new ServiceCollection().AddBazaarVmEgressHyperV();

        using var a = withLookup.BuildServiceProvider();
        using var b = neither.BuildServiceProvider();

        Assert.IsType<HyperVEgressEnforcer>(a.GetRequiredService<IEgressEnforcer>());
        Assert.IsType<UnavailableEgressEnforcer>(b.GetRequiredService<IEgressEnforcer>());
    }
}
