namespace Bazaar.Server.SealedGit;

/// <summary>
/// The OS-specific part of the sealed git module (doc 61: owner-only plaintext folders and the wipe). A provider project
/// (<c>Bazaar.Server.SealedGit.Linux</c> or <c>.Windows</c>) supplies it; the neutral module keeps the walk, the link checks and the wipe flow.
/// </summary>
public interface ISealedGitPlatform
{
    /// <summary>True when the host keeps POSIX file modes: git runs with <c>core.filemode = true</c> and a mount root is checked for mode 0700.</summary>
    bool SupportsUnixFileModes { get; }

    /// <summary>The path git reads as an empty file: <c>/dev/null</c> on Linux, <c>NUL</c> on Windows. Used for <c>GIT_CONFIG_GLOBAL</c> so no user config applies.</summary>
    string NullDevice { get; }

    /// <summary>Creates one folder that only the current user can enter, with the mode or ACL set at creation (never created first and tightened later).</summary>
    /// <exception cref="InvalidOperationException">The folder could not be made owner-only; no folder with default permissions is left behind by this call.</exception>
    void CreateOwnerOnly(string path);

    /// <summary>True when an existing folder is reachable by the current user only (Linux: no group or other permission bit). A platform that cannot check returns true only where the OS gives no such mode to check.</summary>
    bool IsOwnerOnly(string path);

    /// <summary>Number of hard links to the file (its identity on disk). Returns <see cref="int.MaxValue"/>, treated as shared and not zeroed in place, when it cannot be determined.</summary>
    int LinkCount(string path);
}
