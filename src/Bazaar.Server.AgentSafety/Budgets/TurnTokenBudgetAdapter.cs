using Bazaar.Server.Agents.Turns;
using Bazaar.Server.PsychWard.Abstractions;
using Bazaar.Server.Security.Budgets;

namespace Bazaar.Server.AgentSafety.Budgets;

/// <summary>
/// Answers the turn runner's <see cref="ITurnTokenBudget"/> from the agent's token quota (<see cref="ITokenBudgetService"/>, doc 48 section 11).
/// A check that finds a full window tells the Psych Ward once per breach (doc 26: a token hard stop is a trigger; a report that fails never changes
/// the answer). A check that cannot read the spend denies without naming a window and tells the ward nothing, because no quota was breached
/// (doc 15, "Safety stores without a database").
/// </summary>
public sealed class TurnTokenBudgetAdapter(ITokenBudgetService budgets, IWardTriggerIntake? ward = null, QuotaStopNotifier? notice = null) : ITurnTokenBudget
{
    /// <inheritdoc />
    public async Task<TurnBudgetDecision> CheckAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var decision = await budgets.Peek(agentId.ToString("D"), cancellationToken).ConfigureAwait(false);
        if (decision.Allowed)
            return TurnBudgetDecision.Allow with { Remaining = decision.Remaining };

        if (decision.Window is not { } window)
            return TurnBudgetDecision.Deny("the token quota cannot be read, so spending is held (fail closed)");

        await ReportAsync(agentId, window, cancellationToken).ConfigureAwait(false);
        if (notice is not null)
            await notice.NotifyAsync(agentId, decision, cancellationToken).ConfigureAwait(false);
        return TurnBudgetDecision.Deny($"the {window.ToString().ToLowerInvariant()} token quota is used up" + RetryText(decision.RetryAfter));
    }

    /// <inheritdoc />
    public Task RecordAsync(Guid agentId, long tokens, CancellationToken cancellationToken) =>
        budgets.Record(agentId.ToString("D"), tokens, cancellationToken);

    private async Task ReportAsync(Guid agentId, TokenBudgetWindow window, CancellationToken ct)
    {
        if (ward is null)
            return;
        try
        {
            await ward.ReportTokenHardStopAsync(agentId, $"{window} window", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Reporting is best effort, as in TokenBudgetService.TryConsume.
        }
    }

    internal static string RetryText(TimeSpan retryAfter) =>
        retryAfter == TimeSpan.MaxValue || retryAfter <= TimeSpan.Zero ? "" : $" (room again in about {(int)Math.Ceiling(retryAfter.TotalMinutes)} min)";
}
