using Bazaar.Server.Git;
using Bazaar.Server.GitHub.Auth;

namespace Bazaar.Server.Host.Coding;

/// <summary>
/// Leases the short-lived GitHub installation token for a fetch or push (doc 52, the credential seam). It finds the repository in
/// <see cref="IGitRepositoryDirectory"/>, then asks the Identity Service token provider for a token narrowed to that one
/// repository: read contents for a fetch, write contents for a push. The token leaves this class only inside the returned
/// <see cref="GitCredential"/>, which the transport disposes after the call. Lives in the host because only the host holds
/// both the directory and the token provider.
/// </summary>
public sealed class GitHubRepoCredentialSource(IGitRepositoryDirectory? directory, IGitHubTokenProvider? tokens) : IGitCredentialSource
{
    /// <inheritdoc />
    public async Task<GitCredential> LeaseAsync(RepoRef repo, GitOperation operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repo);
        // This source holds only GitHub App tokens. A GitLab (or any other forge) repository is refused here, so a GitHub token never
        // reaches another forge's host. No token is asked for.
        if (!string.Equals(repo.Provider, "github", StringComparison.OrdinalIgnoreCase))
        {
            throw new GitCredentialUnavailableException(repo, operation);
        }

        var repositories = directory ?? throw new InvalidOperationException("No git repository directory is registered, so no credential can be leased.");
        var tokenProvider = tokens ?? throw new InvalidOperationException("No GitHub token provider is registered, so no credential can be leased.");

        var entry = (await repositories.ListAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(r => r.Repo.Provider == repo.Provider && string.Equals(r.Repo.FullName, repo.FullName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"The repository {repo.FullName} is not registered with the host.");
        if (!long.TryParse(entry.InstallationId, out var installationId) || !long.TryParse(entry.ProviderRepositoryId, out var providerRepositoryId))
        {
            throw new InvalidOperationException($"The repository {repo.FullName} has no GitHub installation binding.");
        }

        var permission = operation == GitOperation.Push ? "write" : "read";
        var scope = new GitHubTokenScope(installationId, [providerRepositoryId], new Dictionary<string, string> { ["contents"] = permission });
        var token = await tokenProvider.GetTokenAsync(scope, cancellationToken).ConfigureAwait(false);
        return new GitCredential("x-access-token", token.Value, token.ExpiresAt);
    }
}
