namespace Bazaar.Server.Identity.GitHubApp;

/// <summary>Serves <see cref="IGitHubAppTokenPort"/> from the host-side minter. Every check (lease scope, key) stays in the minter.</summary>
public sealed class GitHubAppTokenPort(GitHubAppTokenMinter minter) : IGitHubAppTokenPort
{
    private readonly GitHubAppTokenMinter _minter = minter ?? throw new ArgumentNullException(nameof(minter));

    /// <inheritdoc />
    public async ValueTask<IdentityInstallationToken> MintInstallationTokenAsync(
        string agentId,
        long installationId,
        IReadOnlyList<string> repositoryNames,
        IReadOnlyDictionary<string, string> permissions,
        TimeSpan lifetime,
        CancellationToken cancellationToken)
    {
        var request = new GitHubAppTokenRequest(installationId, repositoryNames, permissions, lifetime);
        var token = await _minter.MintAsync(agentId, request, cancellationToken).ConfigureAwait(false);
        return new IdentityInstallationToken(token.Token, token.ExpiresAt);
    }
}
