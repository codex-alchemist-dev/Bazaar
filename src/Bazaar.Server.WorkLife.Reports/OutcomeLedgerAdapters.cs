using Bazaar.Server.OutcomeLedger.Abstractions;

namespace Bazaar.Server.WorkLife.Reports;

/// <summary>
/// <see cref="IAcceptedItemSource"/> over the outcome ledger (doc 11 "Read side and consumers", PROPOSED; doc 09 WP11): an accepted item
/// is a PR with an <c>owner_accept</c> outcome attributed to one of the agents. An empty agent list has no items.
/// </summary>
internal sealed class OutcomeLedgerAcceptedItemSource(IOutcomeLedgerReader reader) : IAcceptedItemSource
{
    public async ValueTask<int> CountAcceptedAsync(IReadOnlyList<string> agentIds, DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        if (agentIds.Count == 0)
        {
            return 0;
        }

        return (await reader.CountsAsync(agentIds, from, until, ct).ConfigureAwait(false)).AcceptedPrs;
    }
}

/// <summary>
/// <see cref="IGuardrailSource"/> over the outcome ledger: CI pass rate is passed over all first runs, revert rate is reverted over
/// accepted PRs, owner rejection rate is rejected over accepted plus rejected. A rate with a zero denominator is null.
/// </summary>
internal sealed class OutcomeLedgerGuardrailSource(IOutcomeLedgerReader reader) : IGuardrailSource
{
    public async ValueTask<GuardrailReading> ReadAsync(IReadOnlyList<string> agentIds, DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        if (agentIds.Count == 0)
        {
            return new GuardrailReading(null, null, null);
        }

        var c = await reader.CountsAsync(agentIds, from, until, ct).ConfigureAwait(false);
        return new GuardrailReading(
            Rate(c.CiFirstRunsPassed, c.CiFirstRuns),
            Rate(c.RevertedPrs, c.AcceptedPrs),
            Rate(c.RejectedPrs, c.AcceptedPrs + c.RejectedPrs));
    }

    private static double? Rate(int numerator, int denominator) => denominator == 0 ? null : (double)numerator / denominator;
}
