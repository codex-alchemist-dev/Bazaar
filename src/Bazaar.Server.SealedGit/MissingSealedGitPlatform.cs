namespace Bazaar.Server.SealedGit;

/// <summary>
/// Used when no <see cref="ISealedGitPlatform"/> provider is registered. Fails closed: it refuses to create any folder, so plaintext
/// never lands in a folder with default permissions.
/// </summary>
internal sealed class MissingSealedGitPlatform : ISealedGitPlatform
{
    internal static readonly MissingSealedGitPlatform Instance = new();

    public bool SupportsUnixFileModes => false;

    public string NullDevice => "/dev/null";

    public void CreateOwnerOnly(string path) =>
        throw new InvalidOperationException("No sealed git platform provider is registered (Bazaar.Server.SealedGit.Linux or .Windows); refusing to create a folder with default permissions.");

    public bool IsOwnerOnly(string path) => false;

    public int LinkCount(string path) => int.MaxValue;
}
