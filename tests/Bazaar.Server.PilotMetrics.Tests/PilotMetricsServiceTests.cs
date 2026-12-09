namespace Bazaar.Server.PilotMetrics.Tests;

public sealed class PilotMetricsServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PilotMetric Metric(PilotMetricsReport report, string key) => Assert.Single(report.Metrics, m => m.Key == key);

    [Fact]
    public async Task Fixed_fixtures_give_exact_numbers_per_metric()
    {
        var report = await Fixture.Populated().ReportAsync(null, null, Ct);

        Assert.Equal(PilotMetricsService.Keys, report.Metrics.Select(m => m.Key));

        var flip = Metric(report, "vote_flip_rate");
        Assert.Equal((true, 1L, 4L, 0.25), (flip.Available, flip.Numerator, flip.Denominator, flip.Value));

        var guards = Metric(report, "guard_trips_per_100_threads");
        Assert.Equal((6L, 40L, 15.0), (guards.Numerator, guards.Denominator, guards.Value));

        var tokens = Metric(report, "tokens_per_outcome");
        Assert.Equal((3000L, 4L, 750.0), (tokens.Numerator, tokens.Denominator, tokens.Value));

        var fake = Metric(report, "fake_success_rate");
        Assert.Equal((3L, 10L, 0.3), (fake.Numerator, fake.Denominator, fake.Value));

        var skimmer = Metric(report, "skimmer_miss_rate");
        Assert.Equal((5L, 20L, 0.25), (skimmer.Numerator, skimmer.Denominator, skimmer.Value));
    }

    [Fact]
    public async Task Empty_data_gives_an_explicit_empty_report_with_zero_counts_and_null_rates()
    {
        var report = await Fixture.Empty().ReportAsync(null, null, Ct);

        Assert.Equal(5, report.Metrics.Count);
        foreach (var metric in report.Metrics)
        {
            Assert.True(metric.Available, metric.Key);
            Assert.Null(metric.UnavailableReason);
            Assert.Equal(0L, metric.Numerator);
            Assert.Equal(0L, metric.Denominator);
            Assert.Null(metric.Value);
        }
    }

    [Fact]
    public async Task Metrics_without_a_registered_source_are_unavailable_with_a_reason_and_no_numbers()
    {
        var report = await Fixture.Service().ReportAsync(null, null, Ct);

        Assert.Equal(5, report.Metrics.Count);
        foreach (var metric in report.Metrics)
        {
            Assert.False(metric.Available, metric.Key);
            Assert.False(string.IsNullOrWhiteSpace(metric.UnavailableReason), metric.Key);
            Assert.Null(metric.Numerator);
            Assert.Null(metric.Denominator);
            Assert.Null(metric.Value);
        }
    }

    [Fact]
    public async Task A_source_that_answers_unavailable_keeps_its_own_reason_and_leaves_the_others_alone()
    {
        var service = Fixture.Service(
            flips: MetricReading.Unavailable<VoteFlipFacts>("no votes store"),
            guards: MetricReading.Available(new GuardTripFacts(1)),
            threads: MetricReading.Available(new ThreadFacts(10)),
            fake: MetricReading.Unavailable<FakeSuccessFacts>("check_runs missing"));

        var report = await service.ReportAsync(null, null, Ct);

        Assert.Equal("no votes store", Metric(report, "vote_flip_rate").UnavailableReason);
        Assert.Equal("check_runs missing", Metric(report, "fake_success_rate").UnavailableReason);
        Assert.Equal(10.0, Metric(report, "guard_trips_per_100_threads").Value);
        Assert.False(Metric(report, "tokens_per_outcome").Available);
        Assert.False(Metric(report, "skimmer_miss_rate").Available);
    }

    [Fact]
    public async Task Guard_trips_need_the_thread_source_too()
    {
        var service = Fixture.Service(guards: MetricReading.Available(new GuardTripFacts(3)));

        var guards = Metric(await service.ReportAsync(null, null, Ct), "guard_trips_per_100_threads");

        Assert.False(guards.Available);
        Assert.Contains("thread", guards.UnavailableReason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(guards.Numerator);
    }

    [Fact]
    public async Task Tokens_need_the_outcome_source_too()
    {
        var service = Fixture.Service(tokens: MetricReading.Available(new TokenFacts(500)));

        var tokens = Metric(await service.ReportAsync(null, null, Ct), "tokens_per_outcome");

        Assert.False(tokens.Available);
        Assert.Contains("outcome", tokens.UnavailableReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Tokens_with_no_outcomes_have_a_null_rate_not_zero()
    {
        var service = Fixture.Service(tokens: MetricReading.Available(new TokenFacts(500)), outcomes: MetricReading.Available(new OutcomeFacts(0)));

        var tokens = Metric(await service.ReportAsync(null, null, Ct), "tokens_per_outcome");

        Assert.True(tokens.Available);
        Assert.Equal((500L, 0L), (tokens.Numerator, tokens.Denominator));
        Assert.Null(tokens.Value);
    }

    [Fact]
    public async Task The_window_defaults_to_fourteen_days_ending_now()
    {
        var report = await Fixture.Empty().ReportAsync(null, null, Ct);

        Assert.Equal(Fixture.Now, report.UntilUtc);
        Assert.Equal(Fixture.Now.AddDays(-14), report.FromUtc);
    }

    [Fact]
    public async Task The_default_window_days_setting_is_used()
    {
        var service = Fixture.Service(options: new PilotMetricsOptions { DefaultWindowDays = 3 });

        var report = await service.ReportAsync(null, null, Ct);

        Assert.Equal(Fixture.Now.AddDays(-3), report.FromUtc);
    }

    [Fact]
    public async Task A_given_window_is_kept_and_the_vote_cap_is_passed_to_the_source()
    {
        var flips = new FakeFlips(MetricReading.Available(new VoteFlipFacts(1, 1, 0, Truncated: true)));
        var service = new PilotMetricsService(new PilotMetricsOptions { MaxVotes = 77 }, TimeProvider.System, flips);
        var from = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

        var report = await service.ReportAsync(from, from.AddDays(7), Ct);

        Assert.Equal((from, from.AddDays(7)), (report.FromUtc, report.UntilUtc));
        Assert.Equal(77, flips.LastMaxVotes);
        Assert.True(Metric(report, "vote_flip_rate").Truncated);
    }

    [Fact]
    public async Task Only_until_given_counts_back_the_default_days_from_it()
    {
        var until = new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero);

        var report = await Fixture.Empty().ReportAsync(null, until, Ct);

        Assert.Equal(until.AddDays(-14), report.FromUtc);
    }

    [Fact]
    public async Task Reversed_empty_and_too_long_windows_are_refused()
    {
        var service = Fixture.Empty();
        var t = Fixture.Now;

        await Assert.ThrowsAsync<ArgumentException>(async () => await service.ReportAsync(t, t.AddDays(-1), Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await service.ReportAsync(t, t, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await service.ReportAsync(t.AddDays(-91), t, Ct));
    }
}
