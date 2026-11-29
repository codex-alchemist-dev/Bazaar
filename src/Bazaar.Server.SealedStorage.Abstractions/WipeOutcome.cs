namespace Bazaar.Server.SealedStorage;

/// <summary>What <c>SecureFileWipe.ZeroAndDelete</c> did with one path.</summary>
public enum WipeOutcome
{
    /// <summary>Nothing was there.</summary>
    Missing,

    /// <summary>A regular file with one link: overwritten with zeros through a no-follow handle, then deleted.</summary>
    Zeroed,

    /// <summary>A link or reparse point: the link itself was deleted, its target never opened.</summary>
    DeletedLink,

    /// <summary>A file with more than one hard link: deleted without zeroing, so the other name's content is not destroyed.</summary>
    DeletedShared,

    /// <summary>The file could not be checked (unsupported platform, or it changed between the check and the open): deleted without zeroing.</summary>
    DeletedUnverified,
}
