namespace Bazaar.Server.Git;

/// <summary>
/// No credential could be leased for a git or forge call, so the call is refused before any request leaves the server (doc 52, the
/// token seam). Callers see this type and never a fallback credential. The message names the repository, never a token.
/// </summary>
public sealed class GitCredentialUnavailableException(RepoRef repo, GitOperation operation)
    : Exception($"No {operation} credential is available for {repo.Provider} repository {repo.FullName}, so the call was refused.")
{
    public RepoRef Repo { get; } = repo;

    public GitOperation Operation { get; } = operation;
}
