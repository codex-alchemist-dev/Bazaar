using Bazaar.Server.Council;
using Bazaar.Server.Council.Pilot;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.Observatory;
using Bazaar.Server.Skimmer.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.PilotMetrics;

/// <summary>
/// Vote-flip facts from the Council: decided votes whose decided transition is in the window, classified by the Council's own
/// <see cref="PilotReport"/> (which runs <see cref="FlipClassifier"/>). No classification logic lives here. The store is resolved on
/// each read, so a host without the Council store answers unavailable instead of failing at start.
/// </summary>
public sealed class CouncilVoteFlipSource(IServiceProvider services) : IVoteFlipSource
{
    /// <inheritdoc />
    public async ValueTask<MetricReading<VoteFlipFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, int maxVotes, CancellationToken ct)
    {
        var store = services.GetService<ICouncilStore>();
        if (store is null)
        {
            return MetricReading.Unavailable<VoteFlipFacts>("The Council vote store is not registered, so ballots cannot be read.");
        }

        // The store returns decided votes oldest first, from the window start. One extra id tells whether the cap cut the list.
        var ids = await store.ListDecidedSinceAsync(fromUtc, maxVotes + 1, ct).ConfigureAwait(false);
        var truncated = ids.Count > maxVotes;
        var votes = new List<PilotVote>();
        foreach (var id in ids.Take(maxVotes))
        {
            var decidedAt = (await store.ListTransitionsAsync(id, ct).ConfigureAwait(false))
                .Where(t => t.To == VoteState.Decided)
                .Select(t => (DateTimeOffset?)t.At)
                .LastOrDefault();
            if (decidedAt is not { } at || at < fromUtc || at >= untilUtc)
            {
                continue;
            }

            var ballots = await store.ListBallotsAsync(id, ct).ConfigureAwait(false);
            votes.Add(new PilotVote(id, ballots, TallyChoice: null, OwnerResolution: null, Outcome: null));
        }

        var report = PilotReport.Build(votes, new Dictionary<string, string>(), new PilotSettings());
        return MetricReading.Available(new VoteFlipFacts(report.VoteCount, report.FollowUpVoterCount, report.FlipCount, truncated));
    }
}

/// <summary>
/// Token use from the Observatory <c>usage_hour</c> rollup. A row counts when its hour starts in the window, so a window that is not
/// on the hour covers whole hours only.
/// </summary>
public sealed class UsageHourTokenSource(IServiceProvider services) : IUsageTokenSource
{
    /// <inheritdoc />
    public async ValueTask<MetricReading<TokenFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct)
    {
        var reader = services.GetService<IUsageHourReader>();
        if (reader is null)
        {
            return MetricReading.Unavailable<TokenFacts>("The usage_hour reader is not registered (the Observatory Postgres provider is not installed).");
        }

        var rows = await reader.ReadAsync(fromUtc, untilUtc, ct).ConfigureAwait(false);
        long total = 0;
        foreach (var row in rows)
        {
            var t = row.Tokens;
            total += t.Input + t.CacheWrite5m + t.CacheWrite1h + t.CacheRead + t.Output + t.Thinking;
        }

        return MetricReading.Available(new TokenFacts(total));
    }
}

/// <summary>
/// Skimmer miss facts from the labelled shadow decisions (<see cref="IShadowLabelSource"/>, doc 13 Measurement), filtered to the
/// window by decision time. A miss is a labelled should-wake decision that deferred; the denominator is every labelled should-wake decision.
/// </summary>
public sealed class SkimmerLabelMissSource(IServiceProvider services) : ISkimmerMissSource
{
    /// <inheritdoc />
    public async ValueTask<MetricReading<SkimmerMissFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct)
    {
        var labels = services.GetService<IShadowLabelSource>();
        if (labels is null)
        {
            return MetricReading.Unavailable<SkimmerMissFacts>("The Skimmer label source is not registered (the Skimmer Postgres provider is not installed).");
        }

        long positives = 0;
        long misses = 0;
        foreach (var labelled in await labels.ListLabelledShadowAsync(ct).ConfigureAwait(false))
        {
            if (!labelled.ShouldWake || labelled.Decision.CreatedAt < fromUtc || labelled.Decision.CreatedAt >= untilUtc)
            {
                continue;
            }

            positives++;
            if (!string.Equals(labelled.Decision.Decision, "wake", StringComparison.Ordinal))
            {
                misses++;
            }
        }

        return MetricReading.Available(new SkimmerMissFacts(positives, misses));
    }
}
