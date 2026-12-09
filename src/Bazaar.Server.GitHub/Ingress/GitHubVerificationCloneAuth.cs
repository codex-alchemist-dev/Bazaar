using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Verification;

namespace Bazaar.Server.GitHub.Ingress;

/// <summary>Settings for the verifier principal that clones for server-side verification (PROPOSED, doc 17). Bound from <c>Bazaar:GitHub:Verification</c>.</summary>
public sealed class GitHubVerificationOptions
{
    /// <summary>
    /// The agent id of the dedicated verifier principal that holds the <c>github:repo:&lt;name&gt;</c> credential leases. Empty means no
    /// verifier is configured and verification fails closed. It is never the pull request author's agent.
    /// </summary>
    public string VerifierPrincipalId { get; init; } = string.Empty;
}

/// <summary>
/// Gives server-side verification a read-only clone token (PROPOSED, doc 17 Verification; credential rule). The token is an installation
/// token for the single repository with <c>contents: read</c>, minted by the Identity Service in-process, so the verifier's lease scope
/// <c>github:repo:&lt;name&gt;</c> and the key checks apply. With no verifier principal, no installation id or no token port the result is
/// "unavailable" with a reason and nothing is cloned.
/// </summary>
public sealed class GitHubVerificationCloneAuth(
    IGitHubAppTokenPort? port,
    GitHubVerificationOptions options,
    GitHubIngressOptions ingress,
    Uri? webBase = null) : IVerificationCloneAuth
{
    private static readonly TimeSpan _lifetime = TimeSpan.FromMinutes(20);
    private static readonly Dictionary<string, string> _contentsRead = new(StringComparer.Ordinal) { ["contents"] = "read" };

    /// <inheritdoc />
    public async ValueTask<CloneCredentialResult> AcquireAsync(string repoFullName, CancellationToken ct = default)
    {
        if (port is null)
        {
            return CloneCredentialResult.Unavailable("the Identity Service GitHub token port is not registered");
        }

        if (string.IsNullOrWhiteSpace(options.VerifierPrincipalId))
        {
            return CloneCredentialResult.Unavailable("no verifier principal is configured (Bazaar:GitHub:Verification:VerifierPrincipalId)");
        }

        if (ingress.InstallationId <= 0)
        {
            return CloneCredentialResult.Unavailable("no GitHub App installation id is configured (Bazaar:GitHub:Ingress:InstallationId)");
        }

        var slash = repoFullName.IndexOf('/', StringComparison.Ordinal);
        var name = slash >= 0 ? repoFullName[(slash + 1)..] : repoFullName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return CloneCredentialResult.Unavailable("the repository name is empty");
        }

        try
        {
            var token = await port.MintInstallationTokenAsync(options.VerifierPrincipalId, ingress.InstallationId, [name], _contentsRead, _lifetime, ct).ConfigureAwait(false);
            return CloneCredentialResult.Available(new CloneCredential((webBase ?? GitHubEndpointSettings.DefaultWebBaseAddress).AbsoluteUri, "x-access-token", token.Token));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The minter's messages can name agents and repositories, so only a fixed reason is passed on.
            return CloneCredentialResult.Unavailable("the Identity Service refused or failed to mint a clone token");
        }
    }
}
