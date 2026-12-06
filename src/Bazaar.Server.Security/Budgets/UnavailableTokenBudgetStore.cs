using Bazaar.Degradation;
using Bazaar.Server.Security.KillSwitch;

namespace Bazaar.Server.Security.Budgets;

/// <summary>
/// <see cref="ITokenBudgetStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback in a default install). The
/// spend log cannot be read or kept, so budget consumption is denied: <see cref="TryConsume"/> answers a denial (nothing recorded, no
/// window named) and the other calls throw <see cref="PartUnavailableException"/>. Pruning has nothing to prune and succeeds, so the
/// service reaches the denial.
/// </summary>
public sealed class UnavailableTokenBudgetStore(DegradedPart part) : ITokenBudgetStore
{
    /// <summary>How long a caller is told to wait before it asks again. A hint only; the store stays denied until a database exists.</summary>
    public static readonly TimeSpan RetryHint = TimeSpan.FromMinutes(1);

    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task Append(string agentId, DateTimeOffset at, long tokens, CancellationToken ct = default) =>
        Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<TokenBudgetSpend>> LoadSince(string agentId, DateTimeOffset since, CancellationToken ct = default) =>
        Task.FromException<IReadOnlyList<TokenBudgetSpend>>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task PruneOlderThan(DateTimeOffset instant, CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<TokenBudgetDecision> TryConsume(string agentId, DateTimeOffset at, long tokens, TokenBudgetOptions limits, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentOutOfRangeException.ThrowIfNegative(tokens);
        ArgumentNullException.ThrowIfNull(limits);
        return Task.FromResult(new TokenBudgetDecision(Allowed: false, Window: null, Remaining: 0, RetryAfter: RetryHint));
    }
}
