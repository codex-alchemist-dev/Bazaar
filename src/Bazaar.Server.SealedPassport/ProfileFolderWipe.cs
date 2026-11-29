using Bazaar.Server.SealedStorage;

namespace Bazaar.Server.SealedPassport;

/// <summary>
/// Folder helpers for plaintext profile folders. Wiping goes through <see cref="SecureFileWipe"/>: nothing follows a link, files are zeroed through a
/// no-follow handle with their identity re-checked, and a file with several hard links is deleted without zeroing.
/// </summary>
internal static class ProfileFolderWipe
{
    /// <summary>Zero-wipes and removes the tree. Returns the first failure (a refused link root included), or null.</summary>
    public static Exception? WipeAndDelete(string dir)
    {
        try
        {
            return SecureFileWipe.WipeTree(dir);
        }
        catch (InvalidOperationException ex)
        {
            return ex;
        }
    }
}
