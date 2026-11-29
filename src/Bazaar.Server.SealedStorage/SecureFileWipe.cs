namespace Bazaar.Server.SealedStorage;

/// <summary>
/// Link-safe removal of plaintext (doc 61). Walking never descends into a link. A file is zeroed only through a handle opened without following a
/// final link (done by the registered <see cref="ISecureFileZeroer"/> provider: <c>O_NOFOLLOW</c> on Linux, <c>FILE_FLAG_OPEN_REPARSE_POINT</c> on Windows), after its identity is re-checked on that handle; a file
/// with more than one hard link is deleted without zeroing. Every component between the wipe root and the path is re-checked for links before the
/// open and before the delete. The residual race is a parent folder swapped for a link between that re-check and the system call; the folders this
/// is used on are owner-only, so only the service account can make that swap.
/// </summary>
public static class SecureFileWipe
{
    /// <summary>True for an existing symbolic link, junction or other reparse point.</summary>
    public static bool IsLink(FileSystemInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        info.Refresh();
        return info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    /// <summary>True when <paramref name="path"/> exists as a link or reparse point (file or folder form).</summary>
    public static bool IsLink(string path) => IsLink(new FileInfo(path)) || IsLink(new DirectoryInfo(path));

    /// <summary>Walks a folder without descending into links. Returns regular files, links and real folders separately.</summary>
    public static (List<FileInfo> Files, List<FileSystemInfo> Links, List<DirectoryInfo> Dirs) Walk(string root)
    {
        var files = new List<FileInfo>();
        var links = new List<FileSystemInfo>();
        var dirs = new List<DirectoryInfo>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            foreach (var info in pending.Pop().EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
            {
                if (IsLink(info))
                {
                    links.Add(info);
                }
                else if (info is DirectoryInfo d)
                {
                    dirs.Add(d);
                    pending.Push(d);
                }
                else if (info is FileInfo f)
                {
                    files.Add(f);
                }
            }
        }

        return (files, links, dirs);
    }

    /// <summary>
    /// Wipes and removes the folder tree. Refuses (throws <see cref="InvalidOperationException"/>) when <paramref name="dir"/> itself is a link.
    /// Returns the first failure, or null when everything was removed.
    /// </summary>
    public static Exception? WipeTree(string dir) => WipeTree(dir, afterWalk: null);

    /// <summary>As <see cref="WipeTree(string)"/>; <paramref name="afterWalk"/> runs between the walk and the wipe (tests swap paths there).</summary>
    internal static Exception? WipeTree(string dir, Action? afterWalk)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dir);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        if (IsLink(root))
        {
            throw new InvalidOperationException("The folder to wipe is a link; it is not followed or wiped.");
        }

        if (!Directory.Exists(root))
        {
            return null;
        }

        Exception? failure = null;
        try
        {
            var (files, links, dirs) = Walk(root);
            afterWalk?.Invoke();
            foreach (var link in links)
            {
                Try(() => DeleteLinkEntry(link.FullName, root), ref failure);
            }

            foreach (var file in files)
            {
                Try(() => ZeroAndDelete(file.FullName, root), ref failure);
            }

            foreach (var d in dirs.OrderByDescending(x => x.FullName.Length))
            {
                Try(() =>
                {
                    EnsureNoLinkBetween(root, d.FullName, includeLast: false);
                    if (IsLink(d.FullName))
                    {
                        DeleteLinkEntry(d.FullName, root);
                    }
                    else if (Directory.Exists(d.FullName))
                    {
                        // Something that appeared after the walk is wiped the same way.
                        if (Directory.EnumerateFileSystemEntries(d.FullName).Any())
                        {
                            failure ??= WipeTree(d.FullName, null);
                        }

                        if (Directory.Exists(d.FullName))
                        {
                            Directory.Delete(d.FullName);
                        }
                    }
                }, ref failure);
            }

            if (Directory.EnumerateFileSystemEntries(root).Any())
            {
                failure ??= new IOException("Entries appeared in the folder while it was being wiped.");
            }
            else
            {
                Directory.Delete(root);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            failure ??= ex;
        }

        return failure;
    }

    /// <summary>
    /// Zeroes and deletes one file below <paramref name="root"/> without following links (see the type remarks). A link is deleted itself; a file
    /// with several hard links, or one that cannot be verified, is deleted without zeroing.
    /// </summary>
    /// <exception cref="InvalidOperationException">A component between <paramref name="root"/> and the file is a link.</exception>
    public static WipeOutcome ZeroAndDelete(string path, string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = Path.GetFullPath(path);
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        EnsureNoLinkBetween(fullRoot, full, includeLast: false);
        if (IsLink(full))
        {
            File.Delete(full);
            return WipeOutcome.DeletedLink;
        }

        if (!File.Exists(full))
        {
            return WipeOutcome.Missing;
        }

        var outcome = SecureFileZeroerRegistry.Current.Zero(full);
        EnsureNoLinkBetween(fullRoot, full, includeLast: false);
        File.Delete(full);
        return outcome;
    }

    private static void DeleteLinkEntry(string path, string root)
    {
        EnsureNoLinkBetween(root, path, includeLast: false);
        if (new DirectoryInfo(path) is { } d && IsLink(d) && d.Exists)
        {
            // Removes the link (or junction) itself; the target is never entered.
            d.Delete();
        }
        else
        {
            File.Delete(path);
        }
    }

    /// <summary>Throws when any existing component strictly below <paramref name="root"/> on the way to <paramref name="path"/> is a link.</summary>
    private static void EnsureNoLinkBetween(string root, string path, bool includeLast)
    {
        if (IsLink(root))
        {
            throw new InvalidOperationException("The wipe root is a link; nothing below it is touched.");
        }

        var relative = Path.GetRelativePath(root, path);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            throw new InvalidOperationException("The path is not inside the wipe root.");
        }

        var parts = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var current = root;
        for (var i = 0; i < parts.Length - (includeLast ? 0 : 1); i++)
        {
            current = Path.Combine(current, parts[i]);
            if (IsLink(current))
            {
                throw new InvalidOperationException("A folder on the wipe path is a link; nothing below it is touched.");
            }
        }
    }

    private static void Try(Action action, ref Exception? failure)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            failure ??= ex;
        }
    }
}
