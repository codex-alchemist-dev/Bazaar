using Bazaar.Server.CodingGit.Fakes;
using Bazaar.Server.VmTransport;
using Bazaar.Server.VmMounts.Abstractions;

namespace Bazaar.Server.Coding.GuestHost.Tests;

/// <summary>The guest worktree port refuses everything it cannot prove and resolves the doc 17 guest root otherwise.</summary>
public sealed class DirectoryGuestWorktreeSourceTests
{
    [Fact]
    public async Task A_held_worktree_with_an_attached_mount_resolves_to_the_workspace_path_plus_its_share_relative_path()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The real guest agent here is exercised on a Unix path layout.");
        await using var rig = await GuestHostRig.StartAsync();

        var target = await rig.Source(rig.WorkspaceMount()).ResolveAsync(rig.AgentId.ToString("D"), rig.Key, TestContext.Current.CancellationToken);

        Assert.NotNull(target);
        Assert.Equal(rig.Share.TrimEnd('/') + "/" + GuestHostRig.RepoId + "/" + GuestHostRig.Slug, target.GuestRoot);
        Assert.NotNull(target.Files);
    }

    [Fact]
    public async Task Anything_unproven_gives_no_target()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The real guest agent here is exercised on a Unix path layout.");
        await using var rig = await GuestHostRig.StartAsync();
        var ct = TestContext.Current.CancellationToken;
        var agent = rig.AgentId.ToString("D");

        // No mount, a read-only mount, a mount of another host folder, and a mount at another guest path.
        Assert.Null(await rig.Source().ResolveAsync(agent, rig.Key, ct));
        Assert.Null(await rig.Source(rig.WorkspaceMount(mode: MountMode.Ro)).ResolveAsync(agent, rig.Key, ct));
        Assert.Null(await rig.Source(rig.WorkspaceMount(hostPath: Path.Combine(rig.BaseDir, "elsewhere"))).ResolveAsync(agent, rig.Key, ct));
        Assert.Null(await rig.Source(rig.WorkspaceMount() with { GuestPath = "/mnt/other" }).ResolveAsync(agent, rig.Key, ct));
        // A mount of the Soul kind is not the workspace.
        Assert.Null(await rig.Source(rig.WorkspaceMount() with { Kind = MountKind.Soul }).ResolveAsync(agent, rig.Key, ct));

        var good = rig.Source(rig.WorkspaceMount());
        // A key the host does not hold, a different agent, a blank key, and an id that is no GUID.
        Assert.Null(await good.ResolveAsync(agent, "no-such-key", ct));
        Assert.Null(await good.ResolveAsync(Guid.NewGuid().ToString("D"), rig.Key, ct));
        Assert.Null(await good.ResolveAsync(agent, " ", ct));
        Assert.Null(await good.ResolveAsync("not-a-guid", rig.Key, ct));
    }

    [Fact]
    public async Task The_windows_vm_resolves_to_the_windows_workspace_path_with_backslashes_and_no_file_wire()
    {
        await using var rig = await GuestHostRig.StartAsync();
        var ct = TestContext.Current.CancellationToken;
        var agent = rig.AgentId.ToString("D");
        var registry = new GuestChannelRegistry();
        registry.Register(rig.VmId, agent, "vm-win", GuestOs.Windows, rig.Channel);
        var directory = new GuestChannelDirectory(registry, new ListedVms(rig.VmId, "vm-win", GuestOs.Windows));
        const string windowsWorkspace = @"C:\Bazaar\Workspace";
        ScopedMountRow Mount(string guestPath = windowsWorkspace) => rig.WorkspaceMount() with { GuestPath = guestPath, VmId = rig.VmId };
        DirectoryGuestWorktreeSource Source(params ScopedMountRow[] mounts) => new(
            directory, rig.Worktrees, new FixedWorkShareLayout(rig.Share, rig.Passport), new LocalGuestLayout(rig.Share, windowsWorkspace), new ListedMounts(mounts));

        var target = await Source(Mount()).ResolveAsync(agent, rig.Key, GuestOs.Windows, ct);

        Assert.NotNull(target);
        Assert.Equal(windowsWorkspace + @"\" + GuestHostRig.RepoId + @"\" + GuestHostRig.Slug, target.GuestRoot);
        Assert.Null(target.Files);
        // The mount's guest path is compared without case on Windows, and a mount at another path serves nothing.
        Assert.NotNull(await Source(Mount(@"c:\bazaar\workspace\")).ResolveAsync(agent, rig.Key, GuestOs.Windows, ct));
        Assert.Null(await Source(Mount(@"C:\Other")).ResolveAsync(agent, rig.Key, GuestOs.Windows, ct));
        // The Linux question finds no Linux VM in this directory, and no source of Linux-only ports serves Windows by default.
        Assert.Null(await Source(Mount()).ResolveAsync(agent, rig.Key, ct));
    }

    [Fact]
    public void A_path_must_be_strictly_under_the_share_with_plain_segments()
    {
        // The port is handed canonical host paths, so build them in the host's own separator style and root.
        var share = Path.Combine(Path.GetTempPath(), "s");
        Assert.Equal("repo1/task-1", DirectoryGuestWorktreeSource.RelativeUnder(share, Path.Combine(share, "repo1", "task-1")));
        Assert.Null(DirectoryGuestWorktreeSource.RelativeUnder(share, share));
        Assert.Null(DirectoryGuestWorktreeSource.RelativeUnder(share, Path.Combine(share + "2", "repo1")));
        Assert.Null(DirectoryGuestWorktreeSource.RelativeUnder(share, Path.Combine(share, "repo1", "a:b")));
    }
}
