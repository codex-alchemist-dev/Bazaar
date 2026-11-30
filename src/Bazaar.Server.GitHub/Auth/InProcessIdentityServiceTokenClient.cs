using Bazaar.Server.Identity.GitHubApp;

namespace Bazaar.Server.GitHub.Auth;

/// <summary>
/// Gets installation tokens from the Identity Service in-process, through <see cref="IGitHubAppTokenPort"/> (doc 14, doc 21 Tokens).
/// It replaces the HTTP exchange route, which the Identity Service never served. A scope with no agent or no repository names is refused
/// before any key is read, so a token is never widened. Failures come back as response data with a short error code, never as messages
/// that could carry a key or token.
/// </summary>
public sealed class InProcessIdentityServiceTokenClient(IGitHubAppTokenPort port) : IIdentityServiceTokenClient
{
    /// <summary>The lifetime the host asks for. The minter caps it at one hour and the provider refreshes five minutes before expiry.</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(55);

    private readonly IGitHubAppTokenPort _port = port ?? throw new ArgumentNullException(nameof(port));

    public async Task<IdentityTokenResponse> ExchangeAsync(GitHubTokenScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        if (string.IsNullOrWhiteSpace(scope.AgentId))
        {
            return new IdentityTokenResponse(403, null, null, "no_agent");
        }

        if (scope.RepositoryNames is not { Count: > 0 } names)
        {
            return new IdentityTokenResponse(403, null, null, "no_repository");
        }

        try
        {
            var token = await _port.MintInstallationTokenAsync(
                    scope.AgentId,
                    scope.InstallationId,
                    names,
                    new Dictionary<string, string>(scope.Permissions, StringComparer.Ordinal),
                    TokenLifetime,
                    cancellationToken)
                .ConfigureAwait(false);
            return new IdentityTokenResponse(200, token.Token, token.ExpiresAt, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The minter's messages can name agents and repositories; the provider only needs a status and a code.
            return new IdentityTokenResponse(403, null, null, "mint_refused");
        }
    }
}
