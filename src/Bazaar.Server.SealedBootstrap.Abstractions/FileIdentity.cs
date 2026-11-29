namespace Bazaar.Server.SealedBootstrap;

/// <summary>Who a file is: its volume and file number, its hard link count and whether it is a regular file (not a link, device or directory).</summary>
public readonly record struct FileIdentity(ulong Device, ulong Inode, ulong Links, bool IsRegularFile)
{
    /// <summary>True when both name the same file on the same volume.</summary>
    public bool IsSameFile(FileIdentity other) => Device == other.Device && Inode == other.Inode;
}
