using Bazaar.Server.Git;
using Bazaar.Server.OutcomeLedger.Abstractions;

namespace Bazaar.Server.OutcomeLedger.GitHub;

/// <summary>Settings for who a GitHub PR outcome counts for (doc 21, "Merged-PR and revert facts for the outcome ledger", PROPOSED).</summary>
public sealed class GitHubOutcomeAttributionOptions
{
    /// <summary>Configuration section, <c>Bazaar:GitHub:Outcomes</c>.</summary>
    public const string ConfigurationSection = "Bazaar:GitHub:Outcomes";

    /// <summary>The skill tag on every attribution until path-rule tags exist.</summary>
    public string DefaultTag { get; init; } = "unclassified";
}

/// <summary>
/// Turns neutral PR facts into ledger evidence. A merge is not evidence, so <see cref="PrMerged"/> records nothing; <see cref="PrReverted"/>
/// goes to <see cref="GitHubOutcomeIngest"/>, whose revert window and dedupe key apply unchanged. Only <c>github</c> facts are read here.
/// </summary>
public sealed class OutcomeLedgerForgePrFactObserver(GitHubOutcomeIngest ingest) : IForgePrFactObserver
{
    private const string _provider = "github";

    /// <inheritdoc />
    public async Task OnPrFactAsync(ForgePrFact fact, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fact);
        if (fact is PrReverted r && r.Provider == _provider)
        {
            await ingest.IngestAsync(new PullRequestReverted(r.RepoFullName, r.Number, r.RevertNumber, r.OriginalMergedAt, r.OccurredAt), ct).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Resolves who a PR counts for: the stored author login, resolved to a registered agent through the provider's agent directory, with role
/// <c>author</c>. A PR by a login that is not an agent, or one the provider does not know, gives no attribution.
/// </summary>
public sealed class ForgePrAttributionResolver(IForgeMergedPrLookup lookup, IForgeAgentDirectory agents, GitHubOutcomeAttributionOptions options) : IPrAttributionResolver
{
    private const string _provider = "github";

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutcomeAttribution>> ResolveAsync(string repo, int pullRequest, CancellationToken cancellationToken)
    {
        if (await lookup.FindMergedAsync(_provider, repo, pullRequest, cancellationToken).ConfigureAwait(false) is not { AuthorLogin: { Length: > 0 } login })
        {
            return [];
        }

        return await agents.ResolveAgentAsync(_provider, login, cancellationToken).ConfigureAwait(false) is { } agent
            ? [new OutcomeAttribution(agent.ToString("D"), "author", options.DefaultTag)]
            : [];
    }
}

/// <summary>Used when the provider module is not composed: no PR is anyone's.</summary>
public sealed class NoPrAttributionResolver : IPrAttributionResolver
{
    /// <inheritdoc />
    public Task<IReadOnlyList<OutcomeAttribution>> ResolveAsync(string repo, int pullRequest, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OutcomeAttribution>>([]);
}
