namespace Bazaar.Server.PilotMetrics;

/// <summary>
/// What a metric source answered: a value, or an explicit "not available" with the reason. A source that cannot measure a metric
/// says so here; the report then shows the metric as unavailable. It never turns into a zero.
/// </summary>
/// <typeparam name="T">The facts the source reads.</typeparam>
public sealed record MetricReading<T>
{
    internal MetricReading(T? value, string? reason)
    {
        Value = value;
        UnavailableReason = reason;
    }

    /// <summary>The facts, or <c>default</c> when the reading is unavailable.</summary>
    public T? Value { get; }

    /// <summary>Why the metric cannot be read, or null when it can.</summary>
    public string? UnavailableReason { get; }

    /// <summary>True when <see cref="Value"/> holds facts.</summary>
    public bool IsAvailable => UnavailableReason is null;
}

/// <summary>Creates <see cref="MetricReading{T}"/> values.</summary>
public static class MetricReading
{
    /// <summary>An available reading.</summary>
    public static MetricReading<T> Available<T>(T value) => new(value, null);

    /// <summary>An unavailable reading with a non-blank reason.</summary>
    public static MetricReading<T> Unavailable<T>(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new MetricReading<T>(default, reason);
    }
}

/// <summary>Vote-flip facts over a window (doc 10, Pilot metrics): decided votes whose decision fell in the window.</summary>
/// <param name="Votes">Votes read.</param>
/// <param name="FollowUpVoters">Voters with both an independent and a follow-up ballot (the denominator).</param>
/// <param name="Flips">Voters whose choice changed between the two ballots.</param>
/// <param name="Truncated">True when the source stopped at the vote cap, so the numbers cover the oldest votes only.</param>
public sealed record VoteFlipFacts(int Votes, int FollowUpVoters, int Flips, bool Truncated = false);

/// <summary>Reads vote-flip facts. The Council adapter feeds the Council flip classifier and pilot report.</summary>
public interface IVoteFlipSource
{
    /// <summary>Facts for votes decided in <c>[fromUtc, untilUtc)</c>, reading at most <paramref name="maxVotes"/> votes.</summary>
    ValueTask<MetricReading<VoteFlipFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, int maxVotes, CancellationToken ct);
}

/// <summary>Loop-guard trips that happened in a GC in the window.</summary>
/// <param name="Trips">Trips.</param>
public sealed record GuardTripFacts(long Trips);

/// <summary>Reads loop-guard trips (doc 06, Loop guards; table <c>guard_event</c>).</summary>
public interface IGuardTripSource
{
    /// <summary>Trips with a GC whose <c>created_at</c> is in <c>[fromUtc, untilUtc)</c>.</summary>
    ValueTask<MetricReading<GuardTripFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct);
}

/// <summary>Threads in the window: distinct GCs with activity.</summary>
/// <param name="Threads">Distinct GCs.</param>
public sealed record ThreadFacts(long Threads);

/// <summary>Reads how many threads (distinct GCs with activity) there were in a window.</summary>
public interface IThreadActivitySource
{
    /// <summary>Distinct GCs with at least one event in <c>[fromUtc, untilUtc)</c>.</summary>
    ValueTask<MetricReading<ThreadFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct);
}

/// <summary>Model tokens used in the window.</summary>
/// <param name="Tokens">Input, cache, output and thinking tokens added together.</param>
public sealed record TokenFacts(long Tokens);

/// <summary>Reads gateway token use (the <c>usage_hour</c> rollup).</summary>
public interface IUsageTokenSource
{
    /// <summary>Tokens in hours <c>[fromUtc, untilUtc)</c>.</summary>
    ValueTask<MetricReading<TokenFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct);
}

/// <summary>Outcomes in the window: an owner-accepted item or a merged PR.</summary>
/// <param name="Outcomes">Distinct outcomes.</param>
public sealed record OutcomeFacts(long Outcomes);

/// <summary>Reads outcomes. The Postgres provider counts owner accepts from the outcome ledger.</summary>
public interface IOutcomeSource
{
    /// <summary>Distinct outcomes that occurred in <c>[fromUtc, untilUtc)</c>.</summary>
    ValueTask<MetricReading<OutcomeFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct);
}

/// <summary>Verification runs and how many carried a fake-success flag.</summary>
/// <param name="Runs">Verification runs in the window.</param>
/// <param name="FlaggedRuns">Runs with at least one fake-success flag (skip added, #if false added, test removed, assertion removed).</param>
public sealed record FakeSuccessFacts(long Runs, long FlaggedRuns);

/// <summary>Reads persisted fake-success scan results (<c>check_runs.flags</c>).</summary>
public interface IFakeSuccessSource
{
    /// <summary>Runs whose <c>ran_at</c> is in <c>[fromUtc, untilUtc)</c>.</summary>
    ValueTask<MetricReading<FakeSuccessFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct);
}

/// <summary>Skimmer shadow decisions that carry a label, in the window.</summary>
/// <param name="ShouldWake">Labelled shadow decisions whose label says the agent should have woken (the miss-rate denominator).</param>
/// <param name="Misses">Of those, decisions that deferred.</param>
public sealed record SkimmerMissFacts(long ShouldWake, long Misses);

/// <summary>Reads Skimmer shadow labels (doc 13, Measurement).</summary>
public interface ISkimmerMissSource
{
    /// <summary>Labelled shadow decisions created in <c>[fromUtc, untilUtc)</c>.</summary>
    ValueTask<MetricReading<SkimmerMissFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct);
}

/// <summary>One metric in the report. Unavailable means no source could measure it; the numbers are then null, never zero.</summary>
/// <param name="Key">Stable key: <c>vote_flip_rate</c>, <c>guard_trips_per_100_threads</c>, <c>tokens_per_outcome</c>, <c>fake_success_rate</c>, <c>skimmer_miss_rate</c>.</param>
/// <param name="Available">True when a source measured it (possibly over no data).</param>
/// <param name="UnavailableReason">Why it is unavailable; null when available.</param>
/// <param name="Numerator">Count above the line; null when unavailable.</param>
/// <param name="Denominator">Count below the line; null when unavailable.</param>
/// <param name="Value">The rate (see <paramref name="Unit"/>); null when unavailable or the denominator is 0.</param>
/// <param name="Unit">What <paramref name="Value"/> means.</param>
/// <param name="Truncated">True when a source stopped at a cap.</param>
public sealed record PilotMetric(
    string Key,
    bool Available,
    string? UnavailableReason,
    long? Numerator,
    long? Denominator,
    double? Value,
    string Unit,
    bool Truncated = false);

/// <summary>The pilot rollup over <c>[FromUtc, UntilUtc)</c>. Always holds the five metrics, in a fixed order.</summary>
/// <param name="FromUtc">Window start.</param>
/// <param name="UntilUtc">Window end (exclusive).</param>
/// <param name="Metrics">The five metrics.</param>
public sealed record PilotMetricsReport(DateTimeOffset FromUtc, DateTimeOffset UntilUtc, IReadOnlyList<PilotMetric> Metrics);

/// <summary>Builds the pilot metrics report.</summary>
public interface IPilotMetricsService
{
    /// <summary>Reports over the window; both bounds null means the default window ending now.</summary>
    /// <exception cref="ArgumentException">The window is empty, reversed or longer than the configured maximum.</exception>
    ValueTask<PilotMetricsReport> ReportAsync(DateTimeOffset? fromUtc, DateTimeOffset? untilUtc, CancellationToken ct);
}
