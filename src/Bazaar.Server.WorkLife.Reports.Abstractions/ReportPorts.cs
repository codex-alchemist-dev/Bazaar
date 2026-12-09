namespace Bazaar.Server.WorkLife.Reports;

/// <summary>
/// Counts the owner-accepted items the given agents delivered in a window (docs/design/09, "Measuring whether shifts save money",
/// step 3: the outcome is cost per owner-accepted item). The outcome ledger records pull-request level owner accepts, not Kanban items;
/// <c>Bazaar.Server.WorkLife.Reports</c> ships an adapter that counts PRs with an <c>owner_accept</c> outcome attributed to the agents
/// (doc 11, "Read side and consumers", PROPOSED) when an <c>IOutcomeLedgerReader</c> is registered. With no source the report says
/// cost per accepted item is unavailable and why.
/// </summary>
public interface IAcceptedItemSource
{
    /// <summary>The number of items the owner accepted in <c>[from, until)</c> that were delivered by <paramref name="agentIds"/>.</summary>
    ValueTask<int> CountAcceptedAsync(IReadOnlyList<string> agentIds, DateTimeOffset from, DateTimeOffset until, CancellationToken ct);
}

/// <summary>
/// The guardrail figures of doc 09 that usage rows cannot give. Each is a rate over the arm's own items in the window, so arms of
/// different sizes compare. A member the source cannot give is null and the report shows it as unavailable.
/// </summary>
/// <param name="CiPassRate">Share of first CI runs that passed, 0 to 1. Higher is better.</param>
/// <param name="RevertRate">Share of accepted items reverted within 7 days, 0 to 1. Lower is better.</param>
/// <param name="OwnerRejectionRate">Share of reviewed items the owner rejected, 0 to 1. Lower is better.</param>
public sealed record GuardrailReading(double? CiPassRate, double? RevertRate, double? OwnerRejectionRate);

/// <summary>Optional guardrail figures for an arm. Backed by the outcome ledger when a reader is registered (CI pass rate, revert rate, owner rejection rate); otherwise the comparison shows each as unavailable.</summary>
public interface IGuardrailSource
{
    /// <summary>The guardrail rates for the items <paramref name="agentIds"/> delivered in <c>[from, until)</c>.</summary>
    ValueTask<GuardrailReading> ReadAsync(IReadOnlyList<string> agentIds, DateTimeOffset from, DateTimeOffset until, CancellationToken ct);
}
