namespace Bazaar.Server.Identity.GitHubApp;

/// <summary>
/// An installation token minted by the Identity Service. The token is secret, so <see cref="ToString"/> redacts it.
/// </summary>
public sealed record IdentityInstallationToken(string Token, DateTimeOffset ExpiresAt)
{
    /// <summary>Returns the expiry with the token redacted.</summary>
    public override string ToString() => $"IdentityInstallationToken(ExpiresAt={ExpiresAt:O}, Token=[redacted])";
}

/// <summary>
/// The in-process port the GitHub module uses to get installation tokens from the Identity Service (doc 14, doc 21 Tokens). It replaces
/// the HTTP exchange that the Identity Service never served. The port mints host-side only; the token never enters a VM.
/// </summary>
public interface IGitHubAppTokenPort
{
    /// <summary>Mints a token narrowed to the repositories and permissions, for one agent's App and lease.</summary>
    /// <param name="agentId">The agent whose App and lease apply.</param>
    /// <param name="installationId">The App installation that holds the repositories.</param>
    /// <param name="repositoryNames">Bare repository names without the owner.</param>
    /// <param name="permissions">GitHub permission name to access level.</param>
    /// <param name="lifetime">The usable window the host may rely on.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask<IdentityInstallationToken> MintInstallationTokenAsync(
        string agentId,
        long installationId,
        IReadOnlyList<string> repositoryNames,
        IReadOnlyDictionary<string, string> permissions,
        TimeSpan lifetime,
        CancellationToken cancellationToken);
}
