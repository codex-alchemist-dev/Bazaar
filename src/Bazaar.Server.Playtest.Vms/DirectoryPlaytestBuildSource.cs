using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Bazaar.Server.Playtest.Abstractions;

namespace Bazaar.Server.Playtest.Vms;

/// <summary>
/// <see cref="IPlaytestBuildSource"/> over a host directory (docs/design/26 section 7, "Playtest directory build source"). A build ref names a
/// directory under the root. Symlinks and reparse points are never followed or listed, every path is checked to stay inside the build directory,
/// and a tree over <paramref name="maxFiles"/> is refused, not cut.
/// </summary>
public sealed partial class DirectoryPlaytestBuildSource : IPlaytestBuildSource
{
    private readonly string _root;
    private readonly int _maxFiles;

    public DirectoryPlaytestBuildSource(string root, int maxFiles = 100_000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (!Path.IsPathRooted(root))
            throw new ArgumentException("The build root must be an absolute path.", nameof(root));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFiles, 1);
        _root = Path.GetFullPath(root);
        _maxFiles = maxFiles;
    }

    public async Task<IReadOnlyList<PlaytestBuildFile>> ListAsync(string buildRef, CancellationToken cancellationToken)
    {
        var dir = BuildDirectory(buildRef);
        var files = new List<PlaytestBuildFile>();
        foreach (var path in Walk(dir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (files.Count >= _maxFiles)
                throw new InvalidOperationException($"The build has more than {_maxFiles} files.");
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            files.Add(new PlaytestBuildFile(Path.GetRelativePath(dir, path).Replace('\\', '/'), Convert.ToHexStringLower(hash)));
        }

        files.Sort((a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));
        return files;
    }

    public Task<Stream> OpenReadAsync(string buildRef, string relativePath, CancellationToken cancellationToken)
    {
        var dir = BuildDirectory(buildRef);
        if (!VmPlaytestGuestProvider.IsSafe(relativePath))
            throw new ArgumentException("The path is not a plain relative path.", nameof(relativePath));
        var full = Path.GetFullPath(Path.Combine(dir, relativePath));
        if (!full.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.Ordinal) || IsLink(new FileInfo(full)) || HasLinkBetween(dir, full))
            throw new FileNotFoundException("The file is not part of the build.");
        // Seekable, because the guest wire announces the size first.
        return Task.FromResult<Stream>(new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous));
    }

    private string BuildDirectory(string buildRef)
    {
        if (string.IsNullOrEmpty(buildRef) || buildRef is "." or ".." || !SafeRef().IsMatch(buildRef))
            throw new ArgumentException("The build ref is not a plain directory name.", nameof(buildRef));
        var dir = Path.GetFullPath(Path.Combine(_root, buildRef));
        if (!Directory.Exists(dir) || IsLink(new DirectoryInfo(dir)))
            throw new DirectoryNotFoundException("The build does not exist.");
        return dir;
    }

    private static IEnumerable<string> Walk(string dir)
    {
        foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            if (IsLink(entry))
                continue;
            if (entry is DirectoryInfo sub)
            {
                foreach (var inner in Walk(sub.FullName))
                    yield return inner;
            }
            else
            {
                yield return entry.FullName;
            }
        }
    }

    private static bool IsLink(FileSystemInfo info) => info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static bool HasLinkBetween(string dir, string full)
    {
        for (var current = new FileInfo(full).Directory; current is not null && current.FullName.Length > dir.Length; current = current.Parent)
        {
            if (IsLink(current))
                return true;
        }

        return false;
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex SafeRef();
}
