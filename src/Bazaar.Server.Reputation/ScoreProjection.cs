using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Reputation;

/// <summary>
/// The default <see cref="IScoreProjection"/>: reads evidence and runs the pure <see cref="ScoreMath"/>. No snapshot rows are
/// written yet (they need the weights_version rows, which the settings work package owns), so every read is current.
/// </summary>
public sealed class ScoreProjection(IEvidenceSource evidence, WeightPolicy policy, TimeProvider time) : IScoreProjection
{
    public async Task<ScoreView> GetAsync(string agentId, string tag, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        var items = await evidence.ReadAsync(agentId, tag, cancellationToken).ConfigureAwait(false);
        return new ScoreView(agentId, tag, ScoreMath.Compute(items, policy, time.GetUtcNow()), items.Count);
    }

    public async Task<IReadOnlyList<Suggestion>> SuggestAsync(string tag, int limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var agents = await evidence.AgentsWithEvidenceAsync(tag, cancellationToken).ConfigureAwait(false);
        var views = new List<Suggestion>(agents.Count);
        foreach (var agent in agents)
        {
            var view = await GetAsync(agent, tag, cancellationToken).ConfigureAwait(false);
            views.Add(new Suggestion(agent, view.Score, view.EvidenceCount));
        }

        return [.. views.OrderByDescending(s => s.Score.Lcb).ThenBy(s => s.AgentId, StringComparer.Ordinal).Take(limit)];
    }
}

/// <summary>Composition for the score projection.</summary>
public static class ScoreProjectionRegistration
{
    /// <summary>
    /// Registers the projection. The evidence source is a store provider's job (<c>Bazaar.Server.Reputation.Postgres</c> replaces the
    /// empty default); without one the projection sees no evidence.
    /// </summary>
    public static IServiceCollection AddBazaarScoreProjection(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(WeightPolicy.Default);
        services.TryAddSingleton<IEvidenceSource, EmptyEvidenceSource>();
        services.TryAddSingleton<IScoreProjection, ScoreProjection>();
        return services;
    }
}

/// <summary>The default evidence source when no store provider is registered: every agent has no evidence.</summary>
public sealed class EmptyEvidenceSource : IEvidenceSource, Bazaar.Contracts.Persistence.IVolatileStore
{
    public Task<IReadOnlyList<Evidence>> ReadAsync(string agentId, string tag, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Evidence>>([]);

    public Task<IReadOnlyList<string>> AgentsWithEvidenceAsync(string tag, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
}
