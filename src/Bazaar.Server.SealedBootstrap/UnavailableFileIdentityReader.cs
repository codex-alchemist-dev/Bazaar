namespace Bazaar.Server.SealedBootstrap;

/// <summary>
/// The fail-safe identity reader used when no provider is registered: no identity can be read and every directory counts as
/// writable by others, so the store refuses imports (doc 61) and keeps every other operation unchanged.
/// </summary>
internal sealed class UnavailableFileIdentityReader : IFileIdentityReader
{
    public static UnavailableFileIdentityReader Instance { get; } = new();

    public FileIdentity? FromOpenFile(FileStream file) => null;

    public FileIdentity? FromPath(string path) => null;

    public bool IsDirectoryWritableByOthers(string directory) => true;
}
