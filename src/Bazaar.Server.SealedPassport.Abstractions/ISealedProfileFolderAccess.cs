namespace Bazaar.Server.SealedPassport;

/// <summary>
/// The OS-specific half of the plaintext profile folders (doc 61): making a folder only the service account can enter, and checking that the
/// mount root is closed to everyone else. The Windows provider (explicit owner-only DACL) and the Linux provider (Unix mode 0700) each
/// implement it; the neutral module holds no OS-specific code. With no provider registered, every open is refused (fail closed).
/// </summary>
public interface ISealedProfileFolderAccess
{
    /// <summary>Creates a folder only the current service account can enter. A folder that already exists is left as it is.</summary>
    void CreateOwnerOnly(string path);

    /// <summary>Null when the mount root is closed to everyone but the service account (and, on Windows, SYSTEM and Administrators), else the reason it is not.</summary>
    string? CheckRoot(string root);
}
