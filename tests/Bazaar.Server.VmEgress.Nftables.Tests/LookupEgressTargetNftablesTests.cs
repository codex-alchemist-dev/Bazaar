using Bazaar.Server.VmEgress.Enforcers;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.VmEgress.Nftables.Tests;

public sealed class LookupEgressTargetNftablesTests
{
    private static readonly Guid _agent = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private sealed class Lookup(params AgentVmInfo[] vms) : IAgentVmLookup
    {
        public ValueTask<IReadOnlyList<AgentVmInfo>> ListAsync(Guid agentId, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<AgentVmInfo>>(agentId == _agent ? vms : []);
    }

    // Fails the test if the enforcer reaches the host: the resolver result alone must stop it.
    private sealed class NoRoot : IRootCommandRunner
    {
        public Task<HostCommandResult> RunAsync(RootCommand command, CancellationToken ct = default) => throw new InvalidOperationException("The host must not be reached.");
    }

    private static AgentVmInfo Vm(string? name, GuestOs os = GuestOs.Linux, bool retired = false, string? iface = null) =>
        new(Guid.NewGuid(), os, name, retired, iface);

    private static Task<EgressTarget> Resolve(IAgentVmLookup lookup, string agent = "11111111-1111-1111-1111-111111111111") =>
        new LookupEgressTargetResolver(lookup).ResolveAsync(agent, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Without_interface_info_the_interface_is_null_so_the_nftables_enforcer_fails_closed()
    {
        var target = await Resolve(new Lookup(Vm("bazaar-a")));

        Assert.Null(target.GuestInterface);
        var enforcer = new NftablesEgressEnforcer(new LookupEgressTargetResolver(new Lookup(Vm("bazaar-a"))), new NoRoot());
        await Assert.ThrowsAsync<EgressEnforcementException>(() => enforcer.ApplyAsync("11111111-1111-1111-1111-111111111111", Samples.Rules(), TestContext.Current.CancellationToken));
    }
}
