using Bazaar.Client.OfflineSync.PlatformKeys;

namespace Bazaar.Client.OfflineSync.PlatformKeys.Dpapi;

/// <summary>Picks the platform wrapper for the offline queue key: DPAPI on Windows, the key file alone elsewhere (doc 56 section 6).</summary>
public static class PlatformOfflineKeyProtectors
{
    /// <summary>Creates a key provider at <paramref name="path"/> using the platform wrapper.</summary>
    public static ProtectedFileKeyProvider ForPlatform(string path) =>
        new(path, OperatingSystem.IsWindows() ? new DpapiOfflineKeyProtector() : new KeyFileOfflineKeyProtector());
}
