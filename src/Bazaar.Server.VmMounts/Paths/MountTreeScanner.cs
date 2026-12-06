using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmMounts.Canaries;

namespace Bazaar.Server.VmMounts.Paths;

/// <summary>
/// Walks a tree that is about to be shared and refuses it when it holds something the share must not expose: a file the content
/// policy refuses, a link that leaves the tree, or more entries than the scan limit (a tree too big to check is not mounted).
/// A link that stays inside the tree is allowed but never followed, so a loop cannot trap the scan. A file with more than one hard
/// link is refused, and so is a file whose link count the host cannot tell (fail closed, <see cref="IHardLinkProbe"/>).
/// </summary>
/// <remarks>
/// The scan is advisory. It is a point-in-time look at a tree that, for a workspace, the guest can change the next moment, and it
/// cannot see a hard link made after it ran. The control that holds is the provider's rule never to follow a link out of the
/// share (<see cref="IMountProvider"/>); the scan only stops an obviously bad tree from being offered at all.
/// </remarks>
internal static class MountTreeScanner
{
    public static void Scan(string mountRoot, MountKind kind, int maxEntries, bool caseInsensitive, IMountContentPolicy policy, IHardLinkProbe linkProbe)
    {
        var realRoot = HostPathGuard.RealPath(mountRoot, 0);
        var pending = new Stack<string>();
        pending.Push(mountRoot);
        var count = 0;

        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                if (++count > maxEntries)
                    throw new MountRefusedException(
                        MountRefusalReason.ContentRefused, $"The mount tree has more than {maxEntries} entries and cannot be checked.");

                var name = Path.GetFileName(entry);
                // Only the Soul share carries host-planted canaries (and it is read-only to the guest). In any other share the guest can
                // create this folder itself, so it is scanned like every other entry.
                if (kind == MountKind.Soul && directory == mountRoot && name == CanaryRegistry.FolderName)
                    continue;

                var relative = Path.GetRelativePath(mountRoot, entry).Replace('\\', '/');
                if (HostPathGuard.IsLink(entry))
                {
                    if (!LinkStaysInside(entry, realRoot, caseInsensitive))
                        throw new MountRefusedException(
                            MountRefusalReason.LinkNotAllowed, $"'{SafeText.Clean(relative)}' is a link that leads out of the mount tree.");
                    Judge(policy, kind, relative, 0);
                    continue;
                }

                var isDirectory = Directory.Exists(entry);
                if (!isDirectory)
                    CheckHardLinks(linkProbe, entry, relative);
                Judge(policy, kind, relative, isDirectory ? 0 : new FileInfo(entry).Length);
                if (isDirectory)
                    pending.Push(entry);
            }
        }
    }

    /// <summary>
    /// Whether a link resolves to a place inside the tree. A link that cannot be resolved (a loop, too many levels, a permission
    /// error) is treated as leading out: the scan never lets a hostile link turn into a raw IO exception.
    /// </summary>
    private static bool LinkStaysInside(string entry, string realRoot, bool caseInsensitive)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(entry) ? new DirectoryInfo(entry) : new FileInfo(entry);
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            return target is not null && SafeNames.IsUnderOrEqual(realRoot, HostPathGuard.RealPath(target.FullName, 0), caseInsensitive);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>More than one link refuses; an unknown count refuses too (fail closed): a file whose links cannot be counted cannot be proved safe.</summary>
    private static void CheckHardLinks(IHardLinkProbe linkProbe, string entry, string relative)
    {
        var links = linkProbe.GetLinkCount(entry);
        if (links is null)
            throw new MountRefusedException(
                MountRefusalReason.HardLinkCheckUnavailable,
                $"The hard-link check could not be made for '{SafeText.Clean(relative)}' (no hard-link probe for this host, or it could not read the file), so the tree is not mounted.");
        if (links > 1)
            throw new MountRefusedException(
                MountRefusalReason.LinkNotAllowed, $"'{SafeText.Clean(relative)}' has more than one hard link.");
    }

    private static void Judge(IMountContentPolicy policy, MountKind kind, string relative, long length)
    {
        var decision = policy.Evaluate(new MountContentCandidate(kind, MountContentOrigin.MountTree, relative, length));
        if (!decision.Allowed)
            throw new MountRefusedException(MountRefusalReason.ContentRefused, $"'{SafeText.Clean(relative)}' is refused: {SafeText.Clean(decision.Reason)}.");
    }
}
