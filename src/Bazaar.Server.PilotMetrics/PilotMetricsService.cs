namespace Bazaar.Server.PilotMetrics;

/// <summary>
/// Builds the pilot rollup (doc 06 WP12; doc 10, Pilot metrics). Read only. Each metric comes from its port; a port with no
/// registered source, or one that answers unavailable, gives an unavailable metric with a reason, never zero. A source that is
/// available but has no data gives counts of 0 and a null rate.
/// </summary>
public sealed class PilotMetricsService(
    PilotMetricsOptions options,
    TimeProvider clock,
    IVoteFlipSource? flips = null,
    IGuardTripSource? guards = null,
    IThreadActivitySource? threads = null,
    IUsageTokenSource? tokens = null,
    IOutcomeSource? outcomes = null,
    IFakeSuccessSource? fakeSuccess = null,
    ISkimmerMissSource? skimmer = null) : IPilotMetricsService
{
    /// <summary>Metric keys, in report order.</summary>
    public static readonly IReadOnlyList<string> Keys =
        ["vote_flip_rate", "guard_trips_per_100_threads", "tokens_per_outcome", "fake_success_rate", "skimmer_miss_rate"];

    /// <inheritdoc />
    public async ValueTask<PilotMetricsReport> ReportAsync(DateTimeOffset? fromUtc, DateTimeOffset? untilUtc, CancellationToken ct)
    {
        var until = (untilUtc ?? clock.GetUtcNow()).ToUniversalTime();
        var from = (fromUtc ?? until.AddDays(-options.DefaultWindowDays)).ToUniversalTime();
        if (from >= until)
        {
            throw new ArgumentException("fromUtc must be before untilUtc.");
        }

        if (until - from > TimeSpan.FromDays(options.MaxWindowDays))
        {
            throw new ArgumentException($"The window must not be longer than {options.MaxWindowDays} days.");
        }

        var metrics = new List<PilotMetric>(5)
        {
            await FlipAsync(from, until, ct).ConfigureAwait(false),
            await GuardAsync(from, until, ct).ConfigureAwait(false),
            await TokensAsync(from, until, ct).ConfigureAwait(false),
            await FakeSuccessAsync(from, until, ct).ConfigureAwait(false),
            await SkimmerAsync(from, until, ct).ConfigureAwait(false),
        };
        return new PilotMetricsReport(from, until, metrics);
    }

    private async ValueTask<PilotMetric> FlipAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        const string key = "vote_flip_rate";
        const string unit = "flips per follow-up voter";
        if (flips is null)
        {
            return Unavailable(key, unit, "No vote-flip source is registered (the Council module is not installed).");
        }

        var reading = await flips.ReadAsync(from, until, options.MaxVotes, ct).ConfigureAwait(false);
        if (!reading.IsAvailable)
        {
            return Unavailable(key, unit, reading.UnavailableReason!);
        }

        var facts = reading.Value!;
        return Rate(key, unit, facts.Flips, facts.FollowUpVoters, 1.0, facts.Truncated);
    }

    private async ValueTask<PilotMetric> GuardAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        const string key = "guard_trips_per_100_threads";
        const string unit = "loop-guard trips per 100 threads";
        if (guards is null)
        {
            return Unavailable(key, unit, "No loop-guard trip source is registered.");
        }

        if (threads is null)
        {
            return Unavailable(key, unit, "No thread-activity source is registered, so threads cannot be counted.");
        }

        var trips = await guards.ReadAsync(from, until, ct).ConfigureAwait(false);
        if (!trips.IsAvailable)
        {
            return Unavailable(key, unit, trips.UnavailableReason!);
        }

        var count = await threads.ReadAsync(from, until, ct).ConfigureAwait(false);
        if (!count.IsAvailable)
        {
            return Unavailable(key, unit, count.UnavailableReason!);
        }

        return Rate(key, unit, trips.Value!.Trips, count.Value!.Threads, 100.0);
    }

    private async ValueTask<PilotMetric> TokensAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        const string key = "tokens_per_outcome";
        const string unit = "tokens per outcome";
        if (tokens is null)
        {
            return Unavailable(key, unit, "No token-usage source is registered (the Observatory usage rollup is not installed).");
        }

        if (outcomes is null)
        {
            return Unavailable(key, unit, "No outcome source is registered.");
        }

        var used = await tokens.ReadAsync(from, until, ct).ConfigureAwait(false);
        if (!used.IsAvailable)
        {
            return Unavailable(key, unit, used.UnavailableReason!);
        }

        var done = await outcomes.ReadAsync(from, until, ct).ConfigureAwait(false);
        if (!done.IsAvailable)
        {
            return Unavailable(key, unit, done.UnavailableReason!);
        }

        return Rate(key, unit, used.Value!.Tokens, done.Value!.Outcomes, 1.0);
    }

    private async ValueTask<PilotMetric> FakeSuccessAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        const string key = "fake_success_rate";
        const string unit = "flagged verification runs per run";
        if (fakeSuccess is null)
        {
            return Unavailable(key, unit, "No fake-success source is registered (verification results are not persisted by an installed provider).");
        }

        var reading = await fakeSuccess.ReadAsync(from, until, ct).ConfigureAwait(false);
        return reading.IsAvailable
            ? Rate(key, unit, reading.Value!.FlaggedRuns, reading.Value.Runs, 1.0)
            : Unavailable(key, unit, reading.UnavailableReason!);
    }

    private async ValueTask<PilotMetric> SkimmerAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        const string key = "skimmer_miss_rate";
        const string unit = "missed wakes per labelled should-wake decision";
        if (skimmer is null)
        {
            return Unavailable(key, unit, "No Skimmer label source is registered (the Skimmer module is not installed).");
        }

        var reading = await skimmer.ReadAsync(from, until, ct).ConfigureAwait(false);
        return reading.IsAvailable
            ? Rate(key, unit, reading.Value!.Misses, reading.Value.ShouldWake, 1.0)
            : Unavailable(key, unit, reading.UnavailableReason!);
    }

    private static PilotMetric Unavailable(string key, string unit, string reason) =>
        new(key, Available: false, reason, Numerator: null, Denominator: null, Value: null, unit);

    private static PilotMetric Rate(string key, string unit, long numerator, long denominator, double scale, bool truncated = false) =>
        new(key, Available: true, UnavailableReason: null, numerator, denominator, denominator == 0 ? null : numerator * scale / denominator, unit, truncated);
}
