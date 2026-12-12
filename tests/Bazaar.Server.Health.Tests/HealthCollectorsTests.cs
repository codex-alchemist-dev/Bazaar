using Bazaar.Server.Health.Metrics;

namespace Bazaar.Server.Health.Tests;

public class HealthCollectorsTests
{
    private static readonly DateOnly _day = new(2026, 11, 22);

    [Fact]
    public void Sarif_counts_only_warning_level_results_across_runs()
    {
        const string sarif = """
            { "runs": [
              { "results": [ { "level": "warning" }, { "level": "error" }, { "level": "warning" } ] },
              { "results": [ { "level": "note" }, { "level": "warning" } ] },
              { "tool": {} } ] }
            """;
        var s = HealthCollectors.AnalyzerWarnings("p", "dotnet", _day, sarif, "build:1")!;

        Assert.Equal(3, s.Value);
        Assert.Equal(HealthMetricNames.AnalyzerWarnings, s.Metric);
        Assert.Equal("dotnet", s.Dimension);
    }

    [Fact]
    public void A_clean_sarif_log_is_zero_but_garbage_is_a_gap()
    {
        Assert.Equal(0, HealthCollectors.AnalyzerWarnings("p", "dotnet", _day, """{ "runs": [ { "results": [] } ] }""", "b")!.Value);
        Assert.Null(HealthCollectors.AnalyzerWarnings("p", "dotnet", _day, "not json", "b"));
        Assert.Null(HealthCollectors.AnalyzerWarnings("p", "dotnet", _day, """{ "version": "2.1.0" }""", "b"));
        Assert.Null(HealthCollectors.AnalyzerWarnings("p", "dotnet", _day, "[1]", "b"));
    }

    [Fact]
    public void Package_audit_counts_distinct_vulnerable_packages_top_level_and_transitive()
    {
        const string audit = """
            { "projects": [
              { "frameworks": [ {
                "topLevelPackages": [
                  { "id": "A", "resolvedVersion": "1.0", "vulnerabilities": [ { "severity": "High" } ] },
                  { "id": "B", "resolvedVersion": "2.0" } ],
                "transitivePackages": [
                  { "id": "C", "resolvedVersion": "3.0", "vulnerabilities": [ {} ] } ] } ] },
              { "frameworks": [ {
                "topLevelPackages": [ { "id": "A", "resolvedVersion": "1.0", "vulnerabilities": [ {} ] } ] } ] } ] }
            """;
        Assert.Equal(2, HealthCollectors.PackageVulnerabilities("p", _day, audit, "audit:1")!.Value);
        Assert.Equal(0, HealthCollectors.PackageVulnerabilities("p", _day, """{ "projects": [] }""", "a")!.Value);
        Assert.Null(HealthCollectors.PackageVulnerabilities("p", _day, "oops", "a"));
    }

    [Fact]
    public void Reverts_count_per_day_dedupe_shas_and_skip_empty_days()
    {
        var at = new DateTimeOffset(2026, 11, 22, 9, 0, 0, TimeSpan.Zero);
        var samples = HealthCollectors.Reverts("p",
        [
            new("a", at), new("a", at.AddHours(1)), new("b", at.AddHours(2)),
            new("c", at.AddDays(-2)),
        ]);

        Assert.Equal([1d, 2d], samples.Select(s => s.Value));
        Assert.Equal([_day.AddDays(-2), _day], samples.Select(s => s.Bucket));
        Assert.Empty(HealthCollectors.Reverts("p", []));
    }

    [Fact]
    public void Reopened_tasks_and_vote_reversals_use_their_own_metrics()
    {
        var at = new DateTimeOffset(2026, 11, 22, 1, 0, 0, TimeSpan.Zero);
        var reopened = HealthCollectors.ReopenedTasks("p", [new("c1", at), new("c2", at)]);
        var reversed = HealthCollectors.VoteReversals("p", [new("v1", at)]);

        Assert.Equal(HealthMetricNames.ReopenedTasks, Assert.Single(reopened).Metric);
        Assert.Equal(2, reopened[0].Value);
        Assert.Equal(HealthMetricNames.VoteReversals, Assert.Single(reversed).Metric);
    }

    [Fact]
    public void A_ci_run_report_becomes_a_run_fact_and_unreadable_content_is_a_gap()
    {
        var day = new DateOnly(2026, 11, 22);
        var ok = HealthReportFactSource.CiRun(new HealthReport("p", HealthReportKinds.CiRun, "ci", day, "run-1", """{"passed":false}"""));
        Assert.Equal(new Bazaar.Server.Health.Metrics.CiRunFact("run-1", new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero), false), ok);
        Assert.Null(HealthReportFactSource.CiRun(new HealthReport("p", HealthReportKinds.CiRun, "ci", day, "run-2", "nope")));
        Assert.Null(HealthReportFactSource.CiRun(new HealthReport("p", HealthReportKinds.CiRun, "ci", day, "run-3", """{"passed":"yes"}""")));
        Assert.Contains(HealthReportKinds.CiRun, HealthReportKinds.All);
    }

    [Fact]
    public void Loop_guard_trips_count_per_day_and_a_repeated_event_counts_once()
    {
        var at = new DateTimeOffset(2026, 11, 22, 1, 0, 0, TimeSpan.Zero);
        var trips = HealthCollectors.LoopGuardTrips("p", [new("g1", at), new("g1", at), new("g2", at), new("g3", at.AddDays(-1))]);

        Assert.All(trips, t => Assert.Equal(HealthMetricNames.LoopGuardTrips, t.Metric));
        Assert.Equal([1d, 2d], trips.OrderBy(t => t.Bucket).Select(t => t.Value));
        Assert.Empty(HealthCollectors.LoopGuardTrips("p", []));
        Assert.Equal("loop.guard_trips", HealthMetricNames.LoopGuardTrips);
        Assert.Equal(HealthMetricNames.LoopGuardTrips, MoraleSignals.MetricFor(MoraleSignals.LoopGuardTrips));
        Assert.True(HealthMetricNames.IsCount(HealthMetricNames.LoopGuardTrips));
    }

    [Fact]
    public void Work_loop_counts_are_per_day_distinct_and_cycle_time_is_a_mean_that_leaves_out_unstarted_cards()
    {
        var d1 = new DateTimeOffset(2026, 11, 22, 1, 0, 0, TimeSpan.Zero);
        var cards = new CardDoneFact[] { new("a", d1, 2), new("b", d1.AddHours(1), 4), new("c", d1.AddHours(2), null), new("a", d1.AddHours(3), 9), new("d", d1.AddDays(1), null) };

        Assert.Equal([3d, 1d], HealthCollectors.Throughput("p", cards).OrderBy(s => s.Bucket).Select(s => s.Value));
        var cycle = Assert.Single(HealthCollectors.CycleTime("p", cards)); // day two has no card with a start: a gap
        Assert.Equal(3d, cycle.Value); // a and b only; the repeat of a keeps its first cycle, c has none
        Assert.Equal(HealthMetricNames.CycleTimeHours, cycle.Metric);
        Assert.False(HealthMetricNames.IsCount(HealthMetricNames.CycleTimeHours));
        Assert.True(HealthMetricNames.IsCount(HealthMetricNames.Throughput));
        Assert.Empty(HealthCollectors.CycleTime("p", []));
        Assert.Equal([2d], HealthCollectors.StalledCards("p", [new("x", d1), new("x", d1), new("y", d1)]).Select(s => s.Value));
    }

    [Fact]
    public void Ward_and_quota_counts_feed_their_morale_signals()
    {
        var at = new DateTimeOffset(2026, 11, 22, 1, 0, 0, TimeSpan.Zero);
        Assert.Equal([2d], HealthCollectors.WardAdmissions("p", [new("s1", at), new("s2", at), new("s1", at)]).Select(s => s.Value));
        Assert.Equal([1d], HealthCollectors.QuotaStops("p", [new("s1", at)]).Select(s => s.Value));
        Assert.Equal(HealthMetricNames.WardAdmissions, MoraleSignals.MetricFor(MoraleSignals.WardAdmissions));
        Assert.Equal(HealthMetricNames.QuotaStops, MoraleSignals.MetricFor(MoraleSignals.QuotaStops));
        Assert.DoesNotContain(MoraleSignals.WardAdmissions, MoraleSignals.Defaults); // opt-in
        Assert.DoesNotContain(MoraleSignals.QuotaStops, MoraleSignals.Defaults);
    }

    [Fact]
    public void Blocked_share_is_a_ratio_and_an_empty_board_is_a_gap()
    {
        Assert.Equal(0.25, HealthCollectors.BlockedShare("p", _day, 1, 4)!.Value);
        Assert.Equal(0, HealthCollectors.BlockedShare("p", _day, 0, 4)!.Value);
        Assert.Null(HealthCollectors.BlockedShare("p", _day, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => HealthCollectors.BlockedShare("p", _day, 5, 4));
    }

    [Fact]
    public async Task Collected_samples_flow_through_the_store_into_the_report()
    {
        var store = new InMemoryMetricStore();
        var at = new DateTimeOffset(2026, 11, 22, 8, 0, 0, TimeSpan.Zero);
        await store.UpsertAsync([.. HealthCollectors.Reverts("p", [new("a", at)]), HealthCollectors.BlockedShare("p", _day, 1, 5)!], TestContext.Current.CancellationToken);
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(at);
        var report = await new ProjectHealthService(store, clock).GetAsync("p", TestContext.Current.CancellationToken);

        Assert.Equal(1, report.TechDebt.RevertsInWindow);
        Assert.Equal(0.2, report.Morale.Single(m => m.Signal == MoraleSignals.BlockedShare).Trend!.Latest);
    }
}
