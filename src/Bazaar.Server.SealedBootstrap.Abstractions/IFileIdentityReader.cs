namespace Bazaar.Server.SealedBootstrap;

/// <summary>
/// Reads the identity of a file so an import can prove that the file it read and zero-filled is the file it is about to delete, and
/// that nothing else is a hard link to it. Each operating system has its own provider (doc 61 bootstrap identity): Linux uses
/// <c>statx</c>, Windows uses <c>GetFileInformationByHandle</c>. When no provider is registered the store has no identity and refuses
/// every import, so a missing provider fails closed. A provider that cannot answer returns null and the caller fails closed too.
/// </summary>
public interface IFileIdentityReader
{
    /// <summary>The identity of an open file (fstat, or the handle form on Windows). Null when it cannot be read.</summary>
    FileIdentity? FromOpenFile(FileStream file);

    /// <summary>The identity of the file at a path, without following a final link (lstat). Null when it cannot be read.</summary>
    FileIdentity? FromPath(string path);

    /// <summary>
    /// True when the directory lets group or other accounts write into it, so a file in it could be swapped during an import. A
    /// platform that has no such check returns true (fail closed). Windows answers false because its check is the ACL, not the mode.
    /// </summary>
    bool IsDirectoryWritableByOthers(string directory);
}
