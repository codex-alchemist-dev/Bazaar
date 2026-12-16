namespace Bazaar.Server.Identity.GitLab;

/// <summary>
/// A GitLab access token handed out by the Identity Service. The token is secret, so <see cref="ToString"/> redacts it.
/// </summary>
/// <param name="Token">The personal, project or group access token. Never log it.</param>
/// <param name="ExpiresAt">The earlier of the token's own expiry (when the operator recorded one) and the requested lifetime. The host must not use the token after it.</param>
public sealed record IdentityGitLabToken(string Token, DateTimeOffset ExpiresAt)
{
    /// <summary>Returns the expiry with the token redacted.</summary>
    public override string ToString() => $"IdentityGitLabToken(ExpiresAt={ExpiresAt:O}, Token=[redacted])";
}

/// <summary>
/// The in-process port the GitLab provider uses to get an access token from the Identity Service (doc 14, "GitLab access tokens"; doc 21,
/// "GitLab credentials" [PROPOSED]). GitLab has no installation-token exchange, so the token is the one the operator stored for the agent
/// (or for the owner merge credential); the port narrows it by lease, not by minting. The token is read host-side only and never enters a VM.
/// </summary>
public interface IGitLabTokenPort
{
    /// <summary>Returns the token for one agent and one project, after the agent's lease names that project.</summary>
    /// <param name="agentId">The agent whose token and lease apply, or <c>owner-merge</c> for the owner-class merge credential.</param>
    /// <param name="projectPath">The full project path with its groups, for example <c>group/sub/project</c>.</param>
    /// <param name="lifetime">The usable window the host may rely on.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask<IdentityGitLabToken> GetTokenAsync(string agentId, string projectPath, TimeSpan lifetime, CancellationToken cancellationToken);
}
