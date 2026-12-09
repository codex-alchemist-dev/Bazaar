using System.Globalization;
using Bazaar.Server.Git;
using Bazaar.Server.Git.GitHub;
using Bazaar.Server.Identity.GitHubApp;

namespace Bazaar.Server.Community.GitHub.Bridge;

/// <summary>
/// Binds <see cref="ICommunityPullRequestOpener"/> to the neutral forge provider for <c>github</c> (<see cref="IForgeRegistry"/>,
/// doc 52). The provider searches by head branch before creating but its result does not say which path it took, so <c>Reused</c> is
/// always false here (the draft marker in the body keeps a retry from duplicating). The neutral PR carries no GraphQL node id, so
/// the receipt's external id is <c>owner/repo#number</c>. The call runs inside the resolved installation's
/// <see cref="GitHubInstallationScope"/>, so the credential source leases for that installation.
/// </summary>
public sealed class BridgeCommunityPullRequestOpener(IForgeRegistry forges, ICommunityInstallationResolver installations, Uri? webBase = null) : ICommunityPullRequestOpener
{
    private const string _githubProviderId = "github";

    public async Task<PostReceipt> OpenDraftAsync(CommunityPullRequestRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var installation = await installations.ResolveAsync(request.Owner, request.Repo, cancellationToken).ConfigureAwait(false)
                ?? throw BridgeFailure.Refusal("The GitHub App is not installed on that repository.");
            using var scope = GitHubInstallationScope.Use(installation.InstallationId);
            var pr = await forges.Resolve(_githubProviderId).OpenDraftPrAsync(
                new OpenPrRequest(
                    new RepoRef(_githubProviderId, request.Owner + "/" + request.Repo),
                    new BranchName(request.HeadBranch),
                    new BranchName(request.BaseBranch),
                    request.Title,
                    request.Body),
                cancellationToken).ConfigureAwait(false);
            var number = pr.Pr.Number.ToString(CultureInfo.InvariantCulture);
            var url = new Uri((webBase ?? GitHubEndpointSettings.DefaultWebBaseAddress), $"{Uri.EscapeDataString(request.Owner)}/{Uri.EscapeDataString(request.Repo)}/pull/{number}");
            return new PostReceipt($"{request.Owner}/{request.Repo}#{number}", url, Reused: false);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or CommunityPostException))
        {
            throw BridgeFailure.From(ex, "Opening the draft pull request");
        }
    }
}
