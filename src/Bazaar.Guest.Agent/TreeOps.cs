using System.Security.Cryptography;
using Bazaar.Contracts.Vms;

namespace Bazaar.Guest.Agent;

/// <summary>
/// ListTree and DeleteTree (protocol version 4, doc 16 "tree operations"). Both take an absolute guest path that must resolve inside an
/// allowed root; the guest does its own checks and never trusts the host's. A listing carries regular files only (links are never followed),
/// one page at a time. Each request gets exactly one answer.
/// </summary>
internal sealed class TreeOps
{
    /// <summary>Most entries (files and directories) one listing may visit. Past it the answer is an error, not a cut list.</summary>
    internal const int MaxVisited = 200_000;

    /// <summary>Rough byte budget of one page, under <see cref="GuestFrameCodec.MaxFrameBytes"/> with room for the envelope.</summary>
    internal const int PageByteBudget = 800_000;

    private const int _entryOverheadBytes = 120;
    private const int _hashBufferBytes = 64 * 1024;

    private readonly PathGuard _paths;
    private readonly TextWriter _log;

    /// <summary>Creates the handler.</summary>
    public TreeOps(PathGuard paths, TextWriter log)
    {
        _paths = paths;
        _log = log;
    }

    /// <summary>Lists one page and answers with a <see cref="ListTreeResult"/>.</summary>
    public ValueTask ListAsync(ListTree request, OutboundQueue outbound, CancellationToken ct)
    {
        var entries = List(request, out var more, out var error);
        return outbound.SendAsync(new ListTreeResult(Echo(request.Dir), entries, more, error), ct);
    }

    /// <summary>Removes a directory tree and answers with a <see cref="DeleteTreeResult"/>.</summary>
    public ValueTask DeleteAsync(DeleteTree request, OutboundQueue outbound, CancellationToken ct)
    {
        var ok = Delete(request.Dir, out var error);
        return outbound.SendAsync(new DeleteTreeResult(Echo(request.Dir), ok, error), ct);
    }

    private static string Echo(string? path) =>
        path is null ? string.Empty : path.Length > GuestPathRules.MaxPathChars ? path[..GuestPathRules.MaxPathChars] : path;

    private List<GuestTreeEntry> List(ListTree request, out bool more, out string? error)
    {
        more = false;
        error = null;
        var real = request.Dir is { Length: <= GuestPathRules.MaxPathChars } ? _paths.ResolveDirectory(request.Dir) : null;
        if (real is null)
        {
            error = "the path is outside the allowed roots";
            return [];
        }

        var after = request.After ?? string.Empty;
        if (after.Length > GuestPathRules.MaxPathChars)
        {
            error = "the page cursor is too long";
            return [];
        }

        try
        {
            if (!Directory.Exists(real))
            {
                error = "the directory is missing or cannot be read";
                return [];
            }

            var found = new List<(string Rel, string Full, long Size)>();
            var visited = 0;
            var pending = new Stack<string>();
            pending.Push(real);
            while (pending.Count > 0)
            {
                var dir = pending.Pop();
                foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    if (++visited > MaxVisited)
                    {
                        error = $"the tree has more than {MaxVisited} entries";
                        return [];
                    }

                    // A link or reparse point is skipped, never followed and never listed.
                    if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        continue;
                    }

                    if (info is DirectoryInfo)
                    {
                        pending.Push(info.FullName);
                        continue;
                    }

                    var rel = Path.GetRelativePath(real, info.FullName).Replace(Path.DirectorySeparatorChar, '/');
                    if (!GuestPathRules.IsSafeRelative(rel, allowRoot: false, OperatingSystem.IsWindows()))
                    {
                        error = "an entry has a path that is not allowed";
                        return [];
                    }

                    found.Add((rel, info.FullName, ((FileInfo)info).Length));
                }
            }

            found.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
            var page = new List<GuestTreeEntry>();
            var budget = 0;
            foreach (var (rel, full, size) in found)
            {
                if (after.Length > 0 && string.CompareOrdinal(rel, after) <= 0)
                {
                    continue;
                }

                budget += (rel.Length * 2) + _entryOverheadBytes;
                if (page.Count > 0 && budget > PageByteBudget)
                {
                    more = true;
                    break;
                }

                page.Add(new GuestTreeEntry(rel, size, Hash(full, size)));
            }

            if (_paths.ResolveDirectory(request.Dir) != real)
            {
                error = "the directory changed while it was being listed";
                more = false;
                return [];
            }

            return page;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.WriteLine($"ListTree could not read '{Echo(request.Dir)}': {ex.Message}");
            error = "the directory is missing or cannot be read";
            more = false;
            return [];
        }
    }

    private static string Hash(string path, long length)
    {
        // A file that reports no length is never opened: a pipe or device would block or never end. It is listed as empty.
        if (length == 0)
        {
            return Convert.ToHexStringLower(SHA256.HashData([]));
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, _hashBufferBytes, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }

    private bool Delete(string dir, out string? error)
    {
        error = null;
        if (string.IsNullOrEmpty(dir) || dir.Length > GuestPathRules.MaxPathChars || !Path.IsPathFullyQualified(dir))
        {
            error = "the path is outside the allowed roots";
            return false;
        }

        // Strictly inside a root: a root itself is never removed.
        var real = _paths.Resolve(dir);
        if (real is null)
        {
            error = "the path is outside the allowed roots or names a root";
            return false;
        }

        try
        {
            var asked = new FileInfo(dir);
            if (asked.LinkTarget is not null)
            {
                error = "the path is a link, not a directory";
                return false;
            }

            if (!Directory.Exists(real))
            {
                if (File.Exists(real))
                {
                    error = "the path is a file, not a directory";
                    return false;
                }

                return true;
            }

            // Look again right before the delete (narrows, does not close, the race; known gap, doc 16).
            if (_paths.Resolve(dir) != real)
            {
                error = "the path changed while it was being resolved";
                return false;
            }

            Directory.Delete(real, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.WriteLine($"DeleteTree could not remove '{Echo(dir)}': {ex.Message}");
            error = "the directory could not be removed";
            return false;
        }
    }
}
