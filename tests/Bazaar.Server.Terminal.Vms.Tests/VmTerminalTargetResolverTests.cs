using Bazaar.Server.Terminal.Abstractions;
using Bazaar.Server.VmMounts.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Terminal.Vms.Tests;

/// <summary>The resolver over the real channel directory: it finds a running VM of the named agent and fails closed on everything else.</summary>
public class VmTerminalTargetResolverTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TerminalCaller _owner = new("owner", IsOwner: true, IsAgent: false);

    [Fact]
    public async Task A_running_linux_vm_of_the_agent_is_the_target()
    {
        var rig = new Rig();
        var (vm, _) = rig.AddRunningVm(Rig.AgentA, "vm-a");
        var resolver = new VmTerminalTargetResolver(rig.Directory);

        var target = await resolver.ResolveAsync(_owner, Rig.AgentA.ToString("D"), Ct);

        Assert.Equal(new TerminalTarget(Rig.AgentA.ToString("D"), vm.ToString("D")), target);
    }

    [Fact]
    public async Task The_windows_vm_is_used_only_when_there_is_no_linux_vm()
    {
        var rig = new Rig();
        var (windows, _) = rig.AddRunningVm(Rig.AgentA, "win", GuestOs.Windows);
        var resolver = new VmTerminalTargetResolver(rig.Directory);

        Assert.Equal(windows.ToString("D"), (await resolver.ResolveAsync(_owner, Rig.AgentA.ToString("D"), Ct))!.VmId);

        var (linux, _) = rig.AddRunningVm(Rig.AgentA, "lin");
        Assert.Equal(linux.ToString("D"), (await resolver.ResolveAsync(_owner, Rig.AgentA.ToString("D"), Ct))!.VmId);
    }

    [Fact]
    public async Task Another_agents_vm_is_not_a_target()
    {
        var rig = new Rig();
        rig.AddRunningVm(Rig.AgentB, "vm-b");
        var resolver = new VmTerminalTargetResolver(rig.Directory);

        Assert.Null(await resolver.ResolveAsync(_owner, Rig.AgentA.ToString("D"), Ct));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task A_missing_or_malformed_agent_id_resolves_nothing(string? agentId)
    {
        var rig = new Rig();
        rig.AddRunningVm(Rig.AgentA, "vm-a");
        var resolver = new VmTerminalTargetResolver(rig.Directory);

        Assert.Null(await resolver.ResolveAsync(_owner, agentId, Ct));
    }

    [Fact]
    public async Task An_agent_with_two_live_linux_vms_is_ambiguous_and_resolves_nothing()
    {
        var rig = new Rig();
        rig.AddRunningVm(Rig.AgentA, "one");
        rig.AddRunningVm(Rig.AgentA, "two");
        var resolver = new VmTerminalTargetResolver(rig.Directory);

        Assert.Null(await resolver.ResolveAsync(_owner, Rig.AgentA.ToString("D"), Ct));
    }

    [Fact]
    public async Task Without_a_directory_nothing_resolves()
    {
        var resolver = new VmTerminalTargetResolver(null);

        Assert.Null(await resolver.ResolveAsync(_owner, Rig.AgentA.ToString("D"), Ct));
    }

    [Fact]
    public async Task The_component_replaces_the_no_targets_default_and_still_resolves_nothing_without_a_directory()
    {
        var services = new ServiceCollection();
        services.AddBazaarTerminal();
        new TerminalVmsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var resolver = provider.GetRequiredService<ITerminalTargetResolver>();

        Assert.IsType<VmTerminalTargetResolver>(resolver);
        Assert.Null(await resolver.ResolveAsync(_owner, Rig.AgentA.ToString("D"), Ct));
    }
}
