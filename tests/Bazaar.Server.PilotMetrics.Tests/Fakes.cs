namespace Bazaar.Server.PilotMetrics.Tests;

internal sealed class FakeFlips(MetricReading<VoteFlipFacts> reading) : IVoteFlipSource
{
    public int? LastMaxVotes { get; private set; }

    public ValueTask<MetricReading<VoteFlipFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, int maxVotes, CancellationToken ct)
    {
        LastMaxVotes = maxVotes;
        return ValueTask.FromResult(reading);
    }
}

internal sealed class FakeGuards(MetricReading<GuardTripFacts> reading) : IGuardTripSource
{
    public ValueTask<MetricReading<GuardTripFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct) => ValueTask.FromResult(reading);
}

internal sealed class FakeThreads(MetricReading<ThreadFacts> reading) : IThreadActivitySource
{
    public ValueTask<MetricReading<ThreadFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct) => ValueTask.FromResult(reading);
}

internal sealed class FakeTokens(MetricReading<TokenFacts> reading) : IUsageTokenSource
{
    public ValueTask<MetricReading<TokenFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct) => ValueTask.FromResult(reading);
}

internal sealed class FakeOutcomes(MetricReading<OutcomeFacts> reading) : IOutcomeSource
{
    public ValueTask<MetricReading<OutcomeFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct) => ValueTask.FromResult(reading);
}

internal sealed class FakeFakeSuccess(MetricReading<FakeSuccessFacts> reading) : IFakeSuccessSource
{
    public ValueTask<MetricReading<FakeSuccessFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct) => ValueTask.FromResult(reading);
}

internal sealed class FakeSkimmer(MetricReading<SkimmerMissFacts> reading) : ISkimmerMissSource
{
    public ValueTask<MetricReading<SkimmerMissFacts>> ReadAsync(DateTimeOffset fromUtc, DateTimeOffset untilUtc, CancellationToken ct) => ValueTask.FromResult(reading);
}

/// <summary>Every source answering from fixed facts.</summary>
internal static class Fixture
{
    public static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    public static PilotMetricsService Service(
        MetricReading<VoteFlipFacts>? flips = null,
        MetricReading<GuardTripFacts>? guards = null,
        MetricReading<ThreadFacts>? threads = null,
        MetricReading<TokenFacts>? tokens = null,
        MetricReading<OutcomeFacts>? outcomes = null,
        MetricReading<FakeSuccessFacts>? fake = null,
        MetricReading<SkimmerMissFacts>? skimmer = null,
        PilotMetricsOptions? options = null) =>
        new(
            options ?? new PilotMetricsOptions(),
            new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Now),
            flips is null ? null : new FakeFlips(flips),
            guards is null ? null : new FakeGuards(guards),
            threads is null ? null : new FakeThreads(threads),
            tokens is null ? null : new FakeTokens(tokens),
            outcomes is null ? null : new FakeOutcomes(outcomes),
            fake is null ? null : new FakeFakeSuccess(fake),
            skimmer is null ? null : new FakeSkimmer(skimmer));

    public static PilotMetricsService Populated() => Service(
        flips: MetricReading.Available(new VoteFlipFacts(2, 4, 1)),
        guards: MetricReading.Available(new GuardTripFacts(6)),
        threads: MetricReading.Available(new ThreadFacts(40)),
        tokens: MetricReading.Available(new TokenFacts(3000)),
        outcomes: MetricReading.Available(new OutcomeFacts(4)),
        fake: MetricReading.Available(new FakeSuccessFacts(10, 3)),
        skimmer: MetricReading.Available(new SkimmerMissFacts(20, 5)));

    public static PilotMetricsService Empty() => Service(
        flips: MetricReading.Available(new VoteFlipFacts(0, 0, 0)),
        guards: MetricReading.Available(new GuardTripFacts(0)),
        threads: MetricReading.Available(new ThreadFacts(0)),
        tokens: MetricReading.Available(new TokenFacts(0)),
        outcomes: MetricReading.Available(new OutcomeFacts(0)),
        fake: MetricReading.Available(new FakeSuccessFacts(0, 0)),
        skimmer: MetricReading.Available(new SkimmerMissFacts(0, 0)));
}
