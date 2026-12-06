using Bazaar.Server.BrowserPool.Abstractions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.BrowserPool.Tests;

/// <summary>Doc 59 section 7 (DECIDED): <c>browser.placement.anonymous</c> is agent_vm or pool_vm. Only pool_vm opens browsers here.</summary>
public sealed class PlacementTests
{
    private sealed class Throwing : IBrowserPlacementSource
    {
        public ValueTask<BrowserPlacement> GetAnonymousAsync(CancellationToken ct) => throw new InvalidOperationException("store down");
    }

    private static BrowserPoolService Make(Rig rig, IBrowserPlacementSource? placement) =>
        new(Options.Create(rig.Options), rig.Host, rig.Egress, rig.Gate, rig.Audit, rig.Time, placement: placement);

    private static Task<PoolSession> Open(BrowserPoolService pool) =>
        pool.OpenAsync(new PoolSessionRequest("agent-a"), CancellationToken.None);

    [Fact]
    public async Task Agent_vm_placement_refuses_every_open_and_starts_nothing()
    {
        using var rig = new Rig();
        using var pool = Make(rig, new FixedBrowserPlacementSource(BrowserPlacement.AgentVm));

        var ex = await Assert.ThrowsAsync<BrowserPoolException>(() => Open(pool));

        Assert.Equal(PoolFailure.WrongPlacement, ex.Failure);
        Assert.Empty(rig.Host.Started);
        Assert.Empty(rig.Host.Firewalls);
    }

    [Fact]
    public async Task An_unreadable_placement_setting_refuses_fail_closed()
    {
        using var rig = new Rig();
        using var pool = Make(rig, new Throwing());

        var ex = await Assert.ThrowsAsync<BrowserPoolException>(() => Open(pool));

        Assert.Equal(PoolFailure.WrongPlacement, ex.Failure);
        Assert.Empty(rig.Host.Started);
    }

    [Fact]
    public async Task Pool_vm_placement_opens()
    {
        using var rig = new Rig();
        using var pool = Make(rig, new FixedBrowserPlacementSource(BrowserPlacement.PoolVm));

        var session = await Open(pool);

        Assert.NotNull(session);
        Assert.Single(rig.Host.Started);
    }

    [Fact]
    public async Task The_setting_is_read_on_every_open_so_a_change_applies_at_once()
    {
        using var rig = new Rig();
        var placement = BrowserPlacement.PoolVm;
        using var pool = Make(rig, new Switchable(() => placement));

        await Open(pool);
        placement = BrowserPlacement.AgentVm;
        var ex = await Assert.ThrowsAsync<BrowserPoolException>(() => Open(pool));

        Assert.Equal(PoolFailure.WrongPlacement, ex.Failure);
    }

    [Fact]
    public void There_is_no_host_placement_value()
    {
        Assert.Equal(["AgentVm", "PoolVm"], Enum.GetNames<BrowserPlacement>().Order().ToArray());
    }

    private sealed class Switchable(Func<BrowserPlacement> get) : IBrowserPlacementSource
    {
        public ValueTask<BrowserPlacement> GetAnonymousAsync(CancellationToken ct) => ValueTask.FromResult(get());
    }
}
