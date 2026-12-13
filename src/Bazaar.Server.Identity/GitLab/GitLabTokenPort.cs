using Bazaar.Server.Identity.GitHubApp;

namespace Bazaar.Server.Identity.GitLab;

/// <summary>
/// Serves <see cref="IGitLabTokenPort"/> (doc 14, "GitLab access tokens"). The project must be inside the agent's lease before any token is
/// read. The owner-class merge credential (<see cref="OwnerMergeCredential.AgentId"/>) has no lease, and only host code that holds a
/// verified owner signature asks for it. The returned expiry is the earlier of the stored token's expiry and the requested lifetime.
/// </summary>
public sealed class GitLabTokenPort(IGitLabKeyStore keys, LeaseGitLabProjectScope scope, TimeProvider time) : IGitLabTokenPort
{
    private readonly IGitLabKeyStore _keys = keys ?? throw new ArgumentNullException(nameof(keys));
    private readonly LeaseGitLabProjectScope _scope = scope ?? throw new ArgumentNullException(nameof(scope));
    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));

    /// <inheritdoc />
    public async ValueTask<IdentityGitLabToken> GetTokenAsync(string agentId, string projectPath, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        if (lifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "The lifetime must be positive.");
        }

        if (!string.Equals(agentId, OwnerMergeCredential.AgentId, StringComparison.Ordinal))
        {
            var allowed = await _scope.GetAllowedProjectsAsync(agentId, cancellationToken).ConfigureAwait(false);
            if (allowed.Count == 0)
            {
                throw new GitLabScopeException($"Agent '{agentId}' has no GitLab projects in its lease; no token is served.");
            }

            if (!allowed.Contains(projectPath, StringComparer.OrdinalIgnoreCase))
            {
                throw new GitLabScopeException($"Project '{projectPath}' is outside the lease for agent '{agentId}'. The token request is refused.");
            }
        }

        var credentials = await _keys.GetTokenAsync(agentId, cancellationToken).ConfigureAwait(false);
        var usableUntil = _time.GetUtcNow().Add(lifetime);
        var expiresAt = credentials.ExpiresAt is { } own && own < usableUntil ? own : usableUntil;
        return new IdentityGitLabToken(credentials.Token, expiresAt);
    }
}
