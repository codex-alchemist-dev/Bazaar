namespace Bazaar.Server.SealedGit;

/// <summary>Owner-only temp folders, link-safe walking and wiping. Nothing here follows a symlink or reparse point.</summary>
internal static class SecureTemp
{
    internal const string TempPrefix = "bazaar-sealedgit-";

    internal static bool IsLink(FileSystemInfo info) => info.Exists && (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not null);

    /// <summary>Walks a folder without descending into links. Returns files, links and directories separately.</summary>
    internal static (List<FileInfo> Files, List<FileSystemInfo> Links, List<DirectoryInfo> Dirs) Walk(string root)
    {
        var files = new List<FileInfo>();
        var links = new List<FileSystemInfo>();
        var dirs = new List<DirectoryInfo>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            foreach (var info in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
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

    /// <summary>Zero-wipes regular files with a single link, deletes links without following them, and removes the tree. Returns the failure, or null.</summary>
    internal static Exception? WipeAndDelete(ISealedGitPlatform platform, string dir)
    {
        if (!Directory.Exists(dir))
        {
            return null;
        }

        Exception? failure = null;
        try
        {
            var (files, links, dirs) = Walk(dir);
            foreach (var link in links)
            {
                try
                {
                    if (link is DirectoryInfo)
                    {
                        Directory.Delete(link.FullName);
                    }
                    else
                    {
                        File.Delete(link.FullName);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failure ??= ex;
                }
            }

            foreach (var file in files)
            {
                try
                {
                    file.Attributes = FileAttributes.Normal;
                    if (platform.LinkCount(file.FullName) == 1)
                    {
                        ZeroInPlace(file.FullName, file.Length);
                    }

                    file.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failure ??= ex;
                }
            }

            foreach (var d in dirs.OrderByDescending(x => x.FullName.Length))
            {
                try
                {
                    d.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failure ??= ex;
                }
            }

            Directory.Delete(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failure ??= ex;
        }

        return failure;
    }

    private static void ZeroInPlace(string path, long length)
    {
        using var fs = new FileStream(path, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.WriteThrough });
        var zeros = new byte[(int)Math.Clamp(length, 1, 81920)];
        for (long done = 0; done < length; done += zeros.Length)
        {
            fs.Write(zeros, 0, (int)Math.Min(zeros.Length, length - done));
        }

        fs.Flush(true);
    }

    /// <summary>Wipes leftover folders of earlier crashed runs. Call only when no operation of this process is running in <paramref name="tempRoot"/>.</summary>
    internal static List<Exception> SweepStale(ISealedGitPlatform platform, string tempRoot)
    {
        var failures = new List<Exception>();
        if (!Directory.Exists(tempRoot))
        {
            return failures;
        }

        foreach (var stale in Directory.EnumerateDirectories(tempRoot, TempPrefix + "*"))
        {
            if (WipeAndDelete(platform, stale) is { } failure)
            {
                failures.Add(failure);
            }
        }

        return failures;
    }
}
