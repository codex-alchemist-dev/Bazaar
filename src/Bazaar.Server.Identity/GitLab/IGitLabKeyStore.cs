namespace Bazaar.Server.Identity.GitLab;

/// <summary>
/// The access token the operator stored for one agent. The token is secret, so <see cref="ToString"/> redacts it.
/// </summary>
/// <param name="Token">A GitLab personal, project or group access token. Never log it.</param>
/// <param name="ExpiresAt">The token's own expiry when the operator recorded one, else null.</param>
public sealed record GitLabCredentials(string Token, DateTimeOffset? ExpiresAt)
{
    /// <summary>Returns the expiry with the token redacted.</summary>
    public override string ToString() => $"GitLabCredentials(ExpiresAt={ExpiresAt:O}, Token=[redacted])";
}

/// <summary>
/// Returns the GitLab access token for an agent (doc 14: GitLab tokens live in <c>ISecretStore</c>). Only host-side code calls this.
/// No VM, agent tool or browser path may reach it.
/// </summary>
public interface IGitLabKeyStore
{
    /// <summary>Returns the token for the agent.</summary>
    /// <exception cref="GitLabKeyNotFoundException">No token is registered for the agent. The message names no token.</exception>
    ValueTask<GitLabCredentials> GetTokenAsync(string agentId, CancellationToken cancellationToken);
}

/// <summary>The key store used when no secret store is bound: every read fails closed, so no GitLab token is ever served.</summary>
public sealed class UnavailableGitLabKeyStore : IGitLabKeyStore
{
    /// <summary>The one shared instance. It holds no state.</summary>
    public static UnavailableGitLabKeyStore Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask<GitLabCredentials> GetTokenAsync(string agentId, CancellationToken cancellationToken) =>
        ValueTask.FromException<GitLabCredentials>(new GitLabKeyNotFoundException(agentId ?? string.Empty));
}
