using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;
using HostWorkShareLayout = Bazaar.Server.CodingGit.IWorkShareLayout;

namespace Bazaar.Server.Coding.GuestHost;

/// <summary>
/// <see cref="IGuestWorktreeSource"/> over the guest channel directory (doc 17, "Guest worktree root"; doc 16, "Channel directory").
/// The guest root is the guest path of the agent's workspace mount plus the worktree's path relative to the agent's work share, and it is
/// never model-chosen: the worktree key only finds a worktree the host holds. Every condition below that fails gives a null target, so the
/// call is refused and no fallback path is tried.
/// </summary>
/// <remarks>
/// A target needs: a live worktree of this agent (its key held by the worktree directory); a path strictly under the agent's work share
/// with only plain segments; an open channel of the agent's one Linux VM; and an attached, read-write workspace mount on that VM whose host
/// side is that work share and whose guest side is the layout's workspace path. The Windows VM is served only for <c>shell</c> (doc 17 "Freehand profile" item 4): the same checks run against the Windows VM's open channel and its workspace mount, the root is the Windows layout's path (backslashes) plus the worktree, and the file wire is not given, so edits fail closed. A Windows guest on a Linux host has no transport (doc 16 Question 1) and so has no channel.
/// </remarks>
public sealed class DirectoryGuestWorktreeSource(
    IGuestChannelDirectory channels,
    ICodingWorktreeDirectory worktrees,
    HostWorkShareLayout shares,
    IGuestMountLayoutProvider guestLayouts,
    IScopedMountStore mounts) : IGuestWorktreeSource
{
    private readonly IGuestChannelDirectory _channels = channels ?? throw new ArgumentNullException(nameof(channels));
    private readonly ICodingWorktreeDirectory _worktrees = worktrees ?? throw new ArgumentNullException(nameof(worktrees));
    private readonly HostWorkShareLayout _shares = shares ?? throw new ArgumentNullException(nameof(shares));
    private readonly IGuestMountLayoutProvider _guestLayouts = guestLayouts ?? throw new ArgumentNullException(nameof(guestLayouts));
    private readonly IScopedMountStore _mounts = mounts ?? throw new ArgumentNullException(nameof(mounts));

    /// <inheritdoc />
    public ValueTask<GuestWorktreeTarget?> ResolveAsync(string agentId, string worktreeKey, CancellationToken cancellationToken) =>
        ResolveAsync(agentId, worktreeKey, GuestOs.Linux, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<GuestWorktreeTarget?> ResolveAsync(string agentId, string worktreeKey, GuestOs os, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(agentId) || string.IsNullOrWhiteSpace(worktreeKey) || !Guid.TryParse(agentId, out var agent))
        {
            return null;
        }

        var worktree = _worktrees.Find(worktreeKey);
        if (worktree is not { IsActive: true } || !string.Equals(worktree.AgentId, agentId, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string share;
        string path;
        try
        {
            share = WorkSharePaths.Canonicalize(_shares.GetWorktreeRoot(agentId));
            path = WorkSharePaths.Canonicalize(worktree.Path);
        }
        catch (CodingGitException)
        {
            return null;
        }

        var relative = RelativeUnder(share, path);
        if (relative is null)
        {
            return null;
        }

        var guest = await _channels.TryGetAsync(agentId, os, cancellationToken).ConfigureAwait(false);
        if (guest is null)
        {
            return null;
        }

        var windows = os == GuestOs.Windows;
        var workspacePath = _guestLayouts.GetLayout(os).WorkspacePath.TrimEnd('/', '\\');
        var attached = await _mounts.ListAttachedForAgentAsync(agent, cancellationToken).ConfigureAwait(false);
        if (!attached.Any(m => IsWorkShareMount(m, guest.VmId, workspacePath, share, windows)))
        {
            return null;
        }

        // The guest agent's first allowed root is the workspace mount, so the wire's worktree-relative calls get the worktree's path under it.
        if (windows)
        {
            // shortcut: the Windows target serves shell only; file tools and edits fail closed (Files null) until the Windows image's guest agent is proven on a real host.
            return new GuestWorktreeTarget(new GuestChannelBridge(guest.Channel), workspacePath + '\\' + relative.Replace('/', '\\'));
        }

        return new GuestWorktreeTarget(new GuestChannelBridge(guest.Channel), workspacePath + "/" + relative, new MountRelativeGuestChannel(guest.Channel, relative));
    }

    private static bool IsWorkShareMount(ScopedMountRow mount, Guid vmId, string workspacePath, string share, bool windows)
    {
        if (mount.VmId != vmId || mount.Kind != MountKind.Workspace || mount.Mode != MountMode.Rw || mount.DetachedAt is not null
            || !string.Equals(mount.GuestPath.TrimEnd('/', '\\'), workspacePath, windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            return string.Equals(WorkSharePaths.Canonicalize(mount.HostPath).TrimEnd(Path.DirectorySeparatorChar), share.TrimEnd(Path.DirectorySeparatorChar), WorkSharePaths.Comparison);
        }
        catch (CodingGitException)
        {
            return false;
        }
    }

    /// <summary>The worktree's path under the share as plain <c>/</c>-joined segments, or null when it is not strictly under it or a segment is not plain.</summary>
    internal static string? RelativeUnder(string share, string path)
    {
        if (!WorkSharePaths.IsEqualOrUnder(path, share) || string.Equals(path.TrimEnd(Path.DirectorySeparatorChar), share.TrimEnd(Path.DirectorySeparatorChar), WorkSharePaths.Comparison))
        {
            return null;
        }

        var segments = Path.GetRelativePath(share, path).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 0 && segments.All(IsPlainSegment) ? string.Join('/', segments) : null;
    }

    private static bool IsPlainSegment(string segment) =>
        segment is not ("." or "..") && segment.All(c => !char.IsControl(c) && c is not (':' or '\\' or '/'));
}
