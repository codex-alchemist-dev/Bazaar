using Bazaar.Server.Git;
using Bazaar.Server.Git.GitHub;
using LegacyPrRef = Bazaar.Server.GitHub.Adapter.PrRef;
using PrChecksState = Bazaar.Server.GitHub.Adapter.PrChecksState;

namespace Bazaar.Server.GitHub;

/// <summary>
/// How this feature module reaches GitHub for pull-request work: the neutral <see cref="IForgeProvider"/> resolved from
/// <see cref="IForgeRegistry"/> (doc 52, Forges), never a GitHub client of its own. The feature keeps its own
/// installation-carrying <see cref="LegacyPrRef"/> for the PR directory, so this class maps it to the neutral <see cref="PrRef"/> and
/// opens the <see cref="GitHubInstallationScope"/> that tells the host's credential source which installation to lease for.
/// </summary>
internal static class GitHubForge
{
    /// <summary>The provider id of GitHub in <see cref="IForgeRegistry"/>.</summary>
    public const string ProviderId = "github";

    /// <summary>The GitHub forge provider. An unregistered provider is a <see cref="UnknownForgeProviderException"/>.</summary>
    public static IForgeProvider Resolve(IForgeRegistry forges)
    {
        ArgumentNullException.ThrowIfNull(forges);
        return forges.Resolve(ProviderId);
    }

    /// <summary>The neutral reference for a PR of the feature's directory.</summary>
    public static PrRef ToForge(LegacyPrRef pr)
    {
        ArgumentNullException.ThrowIfNull(pr);
        return new PrRef(ProviderId, pr.Owner + "/" + pr.Repo, pr.Number);
    }

    /// <summary>The neutral reference for a repository named by owner and name.</summary>
    public static RepoRef ToRepo(string owner, string repo) => new(ProviderId, owner + "/" + repo);

    /// <summary>
    /// The combined state of the checks on one commit, as the merge gate and the PR read model state it: failing beats pending, no
    /// checks cannot be verified, and success and skipped both count as green.
    /// </summary>
    public static PrChecksState Rollup(IReadOnlyList<CheckRun> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        if (checks.Count == 0)
        {
            return PrChecksState.NoChecks;
        }

        if (checks.Any(c => c.State == CheckState.Failure))
        {
            return PrChecksState.Failing;
        }

        return checks.Any(c => c.State == CheckState.Pending) ? PrChecksState.Pending : PrChecksState.Passing;
    }
}
