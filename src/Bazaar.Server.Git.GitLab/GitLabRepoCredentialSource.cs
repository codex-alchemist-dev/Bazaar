using Bazaar.Server.Identity.GitLab;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Git.GitLab;

/// <summary>
/// Leases the GitLab access token for a fetch, a push or a forge call (doc 52, the credential seam; doc 14, "GitLab access tokens"). It
/// asks the Identity Service port for the token stored for the open <see cref="GitLabAgentScope"/> agent, served only for a project in that
/// agent's lease. A call made inside <see cref="OwnerCredentialScope"/> uses the owner-class merge credential instead. A repository on any
/// other forge is refused here, so a GitLab token never reaches another host. Any refusal from Identity (no lease, no token, expired) becomes
/// <see cref="GitCredentialUnavailableException"/>, which names the repository and never a token. GitLab tokens are static, so the lease is
/// the token with a short usable window, not a minted one.
/// </summary>
public sealed class GitLabRepoCredentialSource(IGitLabTokenPort? tokens) : IGitCredentialSource
{
    /// <summary>The username sent with the token for git over https. GitLab accepts any non-blank name with an access token.</summary>
    public const string GitUsername = "oauth2";

    /// <summary>How long a leased token stays usable by the caller. The caller disposes it after the call.</summary>
    public static readonly TimeSpan LeaseLifetime = TimeSpan.FromMinutes(10);

    /// <inheritdoc />
    public async Task<GitCredential> LeaseAsync(RepoRef repo, GitOperation operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (!string.Equals(repo.Provider, GitLabApiClient.ProviderIdValue, StringComparison.OrdinalIgnoreCase) || tokens is null)
        {
            throw new GitCredentialUnavailableException(repo, operation);
        }

        var agentId = OwnerCredentialScope.Active ? OwnerCredentialScope.CredentialName : GitLabAgentScope.Current;
        if (string.IsNullOrWhiteSpace(agentId))
        {
            throw new GitCredentialUnavailableException(repo, operation);
        }

        IdentityGitLabToken token;
        try
        {
            token = await tokens.GetTokenAsync(agentId, repo.FullName, LeaseLifetime, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // The Identity exceptions name an agent and a project, never a token. The caller sees one typed refusal.
            throw new GitCredentialUnavailableException(repo, operation);
        }

        return new GitCredential(GitUsername, token.Token, token.ExpiresAt);
    }
}

/// <summary>Host composition of the GitLab credential source (doc 52, the credential seam).</summary>
public static class GitLabRepoCredentialSourceRegistration
{
    /// <summary>
    /// Puts <see cref="GitLabRepoCredentialSource"/> behind a <see cref="ForgeRoutingGitCredentialSource"/>: <c>gitlab</c> repositories go to it, every other
    /// forge to the source already bound (GitHub's, or the unbound refusal when none is). Call it after the other forge's source is registered. Calling it
    /// twice changes nothing. The Identity port (<see cref="IGitLabTokenPort"/>) resolves lazily; without it a GitLab lease is refused.
    /// </summary>
    public static IServiceCollection AddBazaarGitLabCredentialSource(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(RoutingMarker)))
        {
            return services;
        }

        services.AddSingleton<RoutingMarker>();
        var existing = services.LastOrDefault(d => d.ServiceType == typeof(IGitCredentialSource));

        if (existing is not null)
        {
            services.Remove(existing);
        }

        services.AddSingleton<IGitCredentialSource>(sp =>
        {
            IGitCredentialSource fallback = existing switch
            {
                null => UnboundGitCredentialSource.Instance,
                { ImplementationInstance: IGitCredentialSource instance } => instance,
                { ImplementationFactory: { } factory } => (IGitCredentialSource)factory(sp),
                { ImplementationType: { } type } => (IGitCredentialSource)ActivatorUtilities.CreateInstance(sp, type),
                _ => UnboundGitCredentialSource.Instance,
            };
            return new ForgeRoutingGitCredentialSource(
                fallback,
                new Dictionary<string, IGitCredentialSource> { [GitLabApiClient.ProviderIdValue] = new GitLabRepoCredentialSource(sp.GetService<IGitLabTokenPort>()) });
        });
        return services;
    }

    private sealed class RoutingMarker;
}
