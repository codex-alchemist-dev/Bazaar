namespace Bazaar.Server.OutcomeLedger.Abstractions;

/// <summary>
/// Counts over a window of the ledger. PR counts are distinct <c>pr_ref</c> values; CI counts are <c>ci_first_run</c> rows.
/// </summary>
/// <param name="AcceptedPrs">Distinct PRs with an <c>owner_accept</c> outcome.</param>
/// <param name="RejectedPrs">Distinct PRs with an <c>owner_reject</c> outcome.</param>
/// <param name="RevertedPrs">Distinct PRs with a <c>revert</c> outcome.</param>
/// <param name="CiFirstRuns">First CI runs recorded.</param>
/// <param name="CiFirstRunsPassed">First CI runs that passed (<c>x = 1</c>).</param>
public sealed record OutcomeCounts(int AcceptedPrs, int RejectedPrs, int RevertedPrs, int CiFirstRuns, int CiFirstRunsPassed);

/// <summary>
/// Read-only view of the outcome ledger for consumers such as the pilot metrics and the shift cost report (doc 11, "Read side and
/// consumers", PROPOSED). Implemented by the Postgres provider over <c>outcome_event</c> and <c>outcome_attribution</c>.
/// </summary>
public interface IOutcomeLedgerReader
{
    /// <summary>
    /// Counts outcomes whose <c>occurred_at</c> is in <c>[from, until)</c>. With <paramref name="agentIds"/> set and not empty, only
    /// outcomes with an attribution row for one of those agents count; null or empty means all agents.
    /// </summary>
    ValueTask<OutcomeCounts> CountsAsync(IReadOnlyList<string>? agentIds, DateTimeOffset from, DateTimeOffset until, CancellationToken ct);
}
