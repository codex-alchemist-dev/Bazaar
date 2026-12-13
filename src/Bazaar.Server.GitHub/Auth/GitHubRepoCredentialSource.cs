using Bazaar.Server.Git;
using Bazaar.Server.Git.GitHub;
using Bazaar.Server.GitHub.Auth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.GitHub.Auth;

/// <summary>
/// Leases the short-lived GitHub installation token for a fetch, a push or a forge call (doc 52, the credential seam). It finds the
/// repository in <see cref="IGitRepositoryDirectory"/>, then asks the Identity Service token provider for a token narrowed to that one
/// repository. A fetch token reads contents and a push token writes contents (as before). Forge API tokens
/// add what the GitHub forge provider needs: pull requests, checks and statuses to read, pull requests to write. The token leaves this class only inside the
/// returned <see cref="GitCredential"/>, which the caller disposes after the call. Lives in the host because only the host holds both
/// the directory and the token provider.
/// <para>
/// The neutral forge contract carries no installation id, so the directory maps the repository to its installation. A caller that
/// already holds an installation (an agent under its own App, the events poller) opens a <see cref="GitHubInstallationScope"/>; the
/// lease then uses that installation and needs no directory entry, narrowing to the repository only when the directory knows it.
/// </para>
/// </summary>
public sealed class GitHubRepoCredentialSource(IGitRepositoryDirectory? directory, IGitHubTokenProvider? tokens, long? ownerMergeInstallationId = null) : IGitCredentialSource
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

        var tokenProvider = tokens ?? throw new InvalidOperationException("No GitHub token provider is registered, so no credential can be leased.");

        // A call made on the owner's signed instruction uses the owner-class credential: its own App and its own installation (doc 14, "Owner merge credential").
        if (OwnerCredentialScope.Active)
        {
            var ownerInstallation = ownerMergeInstallationId
                ?? throw new InvalidOperationException("The owner merge credential has no installation (Bazaar:GitHub:MergeCredential:InstallationId), so the owner's merge cannot reach the forge.");
            var ownerName = repo.FullName.Contains('/') ? repo.FullName[(repo.FullName.IndexOf('/') + 1)..] : repo.FullName;
            var ownerScope = new GitHubTokenScope(ownerInstallation, [], PermissionsFor(operation), OwnerCredentialScope.CredentialName, [ownerName]);
            var ownerToken = await tokenProvider.GetTokenAsync(ownerScope, cancellationToken).ConfigureAwait(false);
            return new GitCredential("x-access-token", ownerToken.Value, ownerToken.ExpiresAt);
        }

        long installationId;
        IReadOnlyList<long> repositoryIds;
        if (GitHubInstallationScope.Current is { } scoped)
        {
            installationId = scoped;
            var known = directory is null ? null : await FindAsync(directory, repo, cancellationToken).ConfigureAwait(false);
            repositoryIds = known is not null && long.TryParse(known.ProviderRepositoryId, out var scopedRepositoryId) ? [scopedRepositoryId] : [];
        }
        else
        {
            var repositories = directory ?? throw new InvalidOperationException("No git repository directory is registered, so no credential can be leased.");
            var entry = await FindAsync(repositories, repo, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The repository {repo.FullName} is not registered with the host.");
            if (!long.TryParse(entry.InstallationId, out installationId) || !long.TryParse(entry.ProviderRepositoryId, out var providerRepositoryId))
            {
                throw new InvalidOperationException($"The repository {repo.FullName} has no GitHub installation binding.");
            }

            repositoryIds = [providerRepositoryId];
        }

        // The lease names the agent (its App and lease) and the bare repository name for the minter's lease check. With no open agent
        // scope the provider refuses the mint, so an unscoped caller never gets a token.
        var bareName = repo.FullName.Contains('/') ? repo.FullName[(repo.FullName.IndexOf('/') + 1)..] : repo.FullName;
        var scope = new GitHubTokenScope(installationId, repositoryIds, PermissionsFor(operation), GitHubAgentScope.Current, [bareName]);
        var token = await tokenProvider.GetTokenAsync(scope, cancellationToken).ConfigureAwait(false);
        return new GitCredential("x-access-token", token.Value, token.ExpiresAt);
    }

    private static async Task<GitRepositoryInfo?> FindAsync(IGitRepositoryDirectory repositories, RepoRef repo, CancellationToken cancellationToken) =>
        (await repositories.ListAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(r => r.Repo.Provider == repo.Provider && string.Equals(r.Repo.FullName, repo.FullName, StringComparison.OrdinalIgnoreCase));

    // Least privilege: a git fetch or push keeps exactly the contents scope it always had. Only the forge API calls (pull requests,
    // checks, statuses) ask for more, and an App without those permissions fails that call with a typed, named error.
    private static Dictionary<string, string> PermissionsFor(GitOperation operation) => operation switch
    {
        GitOperation.Push => new() { ["contents"] = "write" },
        GitOperation.ForgeWrite => new() { ["contents"] = "write", ["pull_requests"] = "write" },
        GitOperation.ForgeRead => new() { ["contents"] = "read", ["pull_requests"] = "read", ["checks"] = "read", ["statuses"] = "read" },
        _ => new() { ["contents"] = "read" },
    };
}

/// <summary>Host composition of the GitHub credential source (doc 52, the credential seam).</summary>
public static class GitHubRepoCredentialSourceRegistration
{
    /// <summary>
    /// Binds <see cref="IGitCredentialSource"/> to <see cref="GitHubRepoCredentialSource"/> unless a host registration made one first
    /// (TryAdd). The forge providers, the events poller, the PR wire handlers and the agent tools all lease through it, so it is bound
    /// whether or not the coding harness is on. Without a GitHub token provider a GitHub lease fails with a clear error and any other
    /// forge is refused with <see cref="GitCredentialUnavailableException"/>, so no request reaches a forge without a credential.
    /// </summary>
    public static IServiceCollection AddBazaarGitHubCredentialSource(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IGitCredentialSource>(sp => new GitHubRepoCredentialSource(
            sp.GetService<IGitRepositoryDirectory>(),
            sp.GetService<IGitHubTokenProvider>(),
            long.TryParse(sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>()?["Bazaar:GitHub:MergeCredential:InstallationId"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var mergeInstallation) ? mergeInstallation : null));
        return services;
    }
}
