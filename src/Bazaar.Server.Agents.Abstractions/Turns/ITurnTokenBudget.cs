namespace Bazaar.Server.Agents.Turns;

/// <summary>
/// The per-agent token quota as the turn runner sees it (doc 48 section 11, doc 06 "Quota and spend limits still apply"). The runner asks
/// <see cref="CheckAsync"/> before each new model call and books what the call reported with <see cref="RecordAsync"/>. The agent safety
/// module answers it from <c>ITokenBudgetService</c>. Quotas are token counts per window (hour, day, week), never money (doc 48 11.2).
/// </summary>
public interface ITurnTokenBudget
{
    /// <summary>Whether the agent has room for another model call now. A denial ends the turn as <see cref="TurnEndReason.TokenBudget"/> before the call is made.</summary>
    Task<TurnBudgetDecision> CheckAsync(Guid agentId, CancellationToken cancellationToken);

    /// <summary>Books the tokens a completed model call used. It records even when that takes a window over its limit, so the next <see cref="CheckAsync"/> denies.</summary>
    Task RecordAsync(Guid agentId, long tokens, CancellationToken cancellationToken);
}

/// <summary>The answer of <see cref="ITurnTokenBudget.CheckAsync"/>.</summary>
/// <param name="Allowed">True when the call may go ahead.</param>
/// <param name="Reason">Why it may not, in words for the log and the turn's notice (the window that is full, or that the spend cannot be read). Null when allowed.</param>
public readonly record struct TurnBudgetDecision(bool Allowed, string? Reason)
{
    /// <summary>The call may go ahead.</summary>
    public static TurnBudgetDecision Allow { get; } = new(true, null);

    /// <summary>
    /// Tokens left in the agent's tightest quota window, when the budget knows it; shown to the model on the per-step meter (doc 06 "Harness
    /// profiles", item 1). Null when unknown. Informational only: it never allows or denies anything.
    /// </summary>
    public long? Remaining { get; init; }

    /// <summary>The call is denied for <paramref name="reason"/>.</summary>
    public static TurnBudgetDecision Deny(string reason) => new(false, reason);
}
