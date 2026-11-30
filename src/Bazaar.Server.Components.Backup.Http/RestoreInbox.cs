namespace Bazaar.Server.Components.Backup.Http;

/// <summary>How a bundle name resolved.</summary>
internal enum RestoreInboxResult
{
    Ok,

    /// <summary>The name is not a plain file name, or the file is a link or a directory.</summary>
    Invalid,

    NotFound,

    /// <summary>No usable inbox is configured.</summary>
    Unavailable,
}

/// <summary>
/// Turns a bundle file name into a path inside the operator's inbox, or refuses. A client can never reach any other path: the name
/// is limited to a short whitelist of characters (no separators, no drive letters, no spaces, no leading or trailing dot), the
/// combined path must equal the inbox plus the name exactly, and a file that is a link of any kind is refused.
/// </summary>
internal static class RestoreInbox
{
    private const int _maxNameLength = 128;

    private static readonly HashSet<string> _reservedStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>True when <paramref name="name"/> is a plain file name this module accepts.</summary>
    internal static bool IsPlainName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > _maxNameLength)
        {
            return false;
        }

        foreach (var c in name)
        {
            var ok = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-';
            if (!ok)
            {
                return false;
            }
        }

        // No leading or trailing dot (also covers "." and ".."), no ".." run; Windows would drop a trailing dot or space.
        if (name[0] == '.' || name[^1] == '.' || name.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var stem = name.Split('.', 2)[0];
        return !_reservedStems.Contains(stem);
    }

    /// <summary>Resolves <paramref name="name"/> in <paramref name="inboxDirectory"/>.</summary>
    internal static RestoreInboxResult Resolve(string? inboxDirectory, string? name, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(inboxDirectory))
        {
            return RestoreInboxResult.Unavailable;
        }

        string inbox;
        try
        {
            inbox = Path.GetFullPath(inboxDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return RestoreInboxResult.Unavailable;
        }

        if (!Directory.Exists(inbox))
        {
            return RestoreInboxResult.Unavailable;
        }

        if (!IsPlainName(name))
        {
            return RestoreInboxResult.Invalid;
        }

        var candidate = Path.Combine(inbox, name!);
        if (!string.Equals(Path.GetFullPath(candidate), candidate, StringComparison.Ordinal)
            || !string.Equals(Path.GetDirectoryName(candidate), inbox.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.Ordinal))
        {
            return RestoreInboxResult.Invalid;
        }

        if (Directory.Exists(candidate))
        {
            return RestoreInboxResult.Invalid;
        }

        var info = new FileInfo(candidate);
        if (info.LinkTarget is not null || (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0))
        {
            return RestoreInboxResult.Invalid;
        }

        if (!info.Exists)
        {
            return RestoreInboxResult.NotFound;
        }

        path = candidate;
        return RestoreInboxResult.Ok;
    }
}
