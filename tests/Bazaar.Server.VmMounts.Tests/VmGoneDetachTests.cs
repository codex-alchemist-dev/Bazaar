using Bazaar.Server.VmMounts.Abstractions;

namespace Bazaar.Server.VmMounts.Tests;

/// <summary>Detach with <see cref="DetachReason.VmGone"/> (doc 16, "Mount recovery"): the VM is not running, so nothing touches the guest.</summary>
public sealed class VmGoneDetachTests
{
    [Fact]
    public async Task A_vm_gone_detach_of_a_soul_mount_detaches_without_write_back_scrub_or_guest_calls()
    {
        using var h = new MountHarness();
        h.WriteHostProfile("Default/Cookies", "trusted");
        var mount = await h.Manager.AttachAsync(h.SoulSpec(), MountHarness.Ct);
        var gets = h.Channel.GetCalls;
        var lists = h.Channel.ListCalls;
        var deletes = h.Channel.DeleteCalls;

        var result = await h.Manager.DetachAsync(mount.MountId, DetachReason.VmGone, MountHarness.Ct);

        Assert.True(result.Detached);
        Assert.Equal(WriteBackOutcome.NotAttempted, result.WriteBack);
        Assert.Empty(h.Scrubber.Requests);
        Assert.Equal(gets, h.Channel.GetCalls);
        Assert.Equal(lists, h.Channel.ListCalls);
        Assert.Equal(deletes, h.Channel.DeleteCalls);
        Assert.Equal("trusted", h.ReadHostProfile("Default/Cookies"));
        Assert.Contains($"detach:{mount.MountId}", h.Provider.Calls);
        Assert.All(h.Store.All, r => Assert.NotNull(r.DetachedAt));
    }

    [Fact]
    public async Task A_vm_gone_detach_of_a_workspace_mount_detaches_and_is_repeatable()
    {
        using var h = new MountHarness();
        h.CreateAgent(h.Agent);
        var mount = await h.Manager.AttachAsync(h.WorkspaceSpec(), MountHarness.Ct);

        var first = await h.Manager.DetachAsync(mount.MountId, DetachReason.VmGone, MountHarness.Ct);
        var second = await h.Manager.DetachAsync(mount.MountId, DetachReason.VmGone, MountHarness.Ct);

        Assert.False(first.WasAlreadyDetached);
        Assert.True(second.WasAlreadyDetached);
        Assert.Empty(h.Scrubber.Requests);
    }
}
