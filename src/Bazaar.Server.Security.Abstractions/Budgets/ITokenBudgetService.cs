namespace Bazaar.Server.Security.Budgets;

/// <summary>
/// Outcome of one <see cref="ITokenBudgetService.TryConsume"/> call.
/// </summary>
/// <param name="Allowed">True when the tokens fit in every window and were recorded.</param>
/// <param name="Window">When denied, the first window (hour, then day, then week) that has no room. Null when allowed.</param>
/// <param name="Remaining">Tokens still available in the tightest window. After the spend when allowed; before it when denied.</param>
/// <param name="RetryAfter">When denied, the time until enough earlier spend leaves the blocking window. <see cref="TimeSpan.Zero"/>
/// when allowed. <see cref="TimeSpan.MaxValue"/> when the call alone is larger than the window limit and can never fit.</param>
public sealed record TokenBudgetDecision(bool Allowed, TokenBudgetWindow? Window, long Remaining, TimeSpan RetryAfter);

/// <summary>
/// Token quota enforcement per agent (doc 48 section 11). A breach denies the call; the caller reports it. Cost never
/// gates work.
/// </summary>
public interface ITokenBudgetService
{
    /// <summary>
    /// Spends <paramref name="tokens"/> for <paramref name="agentId"/> if every window has room. All three windows are
    /// checked before anything is recorded, so a denied call records nothing.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="agentId"/> is null, empty or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tokens"/> is negative.</exception>
    Task<TokenBudgetDecision> TryConsume(string agentId, long tokens, CancellationToken ct = default);

    /// <summary>
    /// Whether <paramref name="agentId"/> has room for at least one more token in every window right now. Records nothing and tells the
    /// Psych Ward nothing, so a wake loop may ask it as often as it likes. A store that cannot be read answers denied with no window (fail
    /// closed, doc 15). The turn runner uses it before each model call and the wake loop uses it before each wake.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="agentId"/> is null, empty or whitespace.</exception>
    Task<TokenBudgetDecision> Peek(string agentId, CancellationToken ct = default);

    /// <summary>
    /// Records tokens the agent has already spent, even when that takes a window over its limit: the model call happened, so the window
    /// must show it and the next <see cref="Peek"/> denies. This is how a turn books the actual usage a model call reported (one call can
    /// overshoot a window; the next call is denied). A store that cannot be written throws.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="agentId"/> is null, empty or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tokens"/> is negative.</exception>
    Task Record(string agentId, long tokens, CancellationToken ct = default);
}
