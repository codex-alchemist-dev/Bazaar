namespace Bazaar.Server.Playtest.Abstractions;

/// <summary>One file of a build: a relative path with <c>/</c> separators and the lower-case hex SHA-256 of its bytes.</summary>
/// <param name="RelativePath">Path under the project root. No leading slash, no <c>..</c>, no backslash, no empty segment.</param>
/// <param name="Sha256">Lower-case hex SHA-256 of the file's bytes.</param>
public sealed record PlaytestBuildFile(string RelativePath, string Sha256);

/// <summary>
/// Where the files of one build come from (doc 26 section 7, "Playtest guest provider"). The VM guest provider copies them into the sandbox
/// guest, because the guest has no network and no mount. Unbound, the provider is unavailable and every run ends <c>ProfileRejected</c>.
/// </summary>
public interface IPlaytestBuildSource
{
    /// <summary>Lists every file of the build, or throws when the build ref is unknown.</summary>
    Task<IReadOnlyList<PlaytestBuildFile>> ListAsync(string buildRef, CancellationToken cancellationToken);

    /// <summary>Opens one file for reading. The stream must be seekable (the guest wire announces the size first). The caller disposes it.</summary>
    Task<Stream> OpenReadAsync(string buildRef, string relativePath, CancellationToken cancellationToken);
}
