using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.Observatory;
using static Bazaar.Server.WorkLife.Reports.Tests.Fixtures;

namespace Bazaar.Server.WorkLife.Reports.Tests;

/// <summary>The report's numbers on fixed fixtures (docs/design/09, WP11). Prices: 0.001 USD per input token on the "priced" model.</summary>
public sealed class ShiftCostReportTests
{
    private const string _weekdays = """[{"days":"Mon-Fri","start":"09:00","end":"17:00"}]""";

    private static ShiftCostRequest Request(DateTimeOffset from, DateTimeOffset until, params ShiftArmRequest[] arms) => new(from, until, null, arms);

    [Fact]
    public async Task Hours_inside_and_outside_a_shift_are_split_exactly()
    {
        // Mon 2026-12-07, shift 09:00 to 17:00 UTC. Costs 1, 2, 4, 8 USD (1000, 2000, 4000, 8000 tokens).
        var rows = new[]
        {
            Row(AgentA, Utc(2026, 12, 7, 8), 1000), Row(AgentA, Utc(2026, 12, 7, 9), 2000, errors: 1),
            Row(AgentA, Utc(2026, 12, 7, 16), 4000), Row(AgentA, Utc(2026, 12, 7, 17), 8000),
        };
        var report = await Service(rows, [Entry(AgentA, "UTC", _weekdays)]).BuildAsync(Request(Utc(2026, 12, 7), Utc(2026, 12, 8)), TestContext.Current.CancellationToken);

        Assert.Equal("estimate", report.CostBasis);
        Assert.Equal("no price provenance is available", report.CostBasisReason);
        Assert.False(report.IsEmpty);
        Assert.Equal(1, report.Body.ShiftCount);
        Assert.Equal(8m, report.Body.ShiftHours);
        Assert.Equal(6m, report.Body.InShift.CostUsd);
        Assert.Equal(9m, report.Body.OffShift.CostUsd);
        Assert.Equal(20m, report.Body.InShift.Calls);
        Assert.Equal(1m, report.Body.InShift.ErrorCalls);
        Assert.Equal(0, report.Body.StraddlingHourRows);
        Assert.Equal(6m, report.Body.CostPerShift.Value);
        Assert.Equal(15m, report.Body.Total.CostUsd);
    }

    [Fact]
    public async Task An_hour_that_straddles_a_shift_edge_is_split_by_fraction()
    {
        // Shift 09:30 to 17:30: the 09:00 and 17:00 hours are half inside. Costs 2 and 4 USD; cache reads 3000 of 4000 input-side tokens.
        var rows = new[] { Row(AgentA, Utc(2026, 12, 7, 9), 1000, cacheRead: 3000), Row(AgentA, Utc(2026, 12, 7, 17), 4000) };
        var json = """[{"days":"Mon-Fri","start":"09:30","end":"17:30"}]""";
        var report = await Service(rows, [Entry(AgentA, "UTC", json)]).BuildAsync(Request(Utc(2026, 12, 7), Utc(2026, 12, 8)), TestContext.Current.CancellationToken);

        Assert.Equal(2, report.Body.StraddlingHourRows);
        Assert.Equal(0.5m + 2m, report.Body.InShift.CostUsd);
        Assert.Equal(0.5m + 2m, report.Body.OffShift.CostUsd);
        Assert.Equal(10m, report.Body.InShift.Calls);
        Assert.Equal(0.375m, report.Body.Total.CacheHitRatio); // 3000 cache-read of 8000 input-side tokens
    }

    [Fact]
    public async Task A_shift_that_crosses_midnight_is_one_shift_and_clips_at_the_window()
    {
        // Mon-Fri 22:00 to 06:00. From Mon 00:00 to Wed 00:00: Mon 22:00 to Tue 06:00 (8 h) and Tue 22:00 to Wed 00:00 (2 h, clipped).
        var rows = new[]
        {
            Row(AgentA, Utc(2026, 12, 7, 23), 1000), Row(AgentA, Utc(2026, 12, 8, 5), 2000),
            Row(AgentA, Utc(2026, 12, 8, 6), 4000), Row(AgentA, Utc(2026, 12, 7, 3), 8000),
        };
        var json = """[{"days":"Mon-Fri","start":"22:00","end":"06:00"}]""";
        var report = await Service(rows, [Entry(AgentA, "UTC", json)]).BuildAsync(Request(Utc(2026, 12, 7), Utc(2026, 12, 9)), TestContext.Current.CancellationToken);

        Assert.Equal(2, report.Body.ShiftCount);
        Assert.Equal(10m, report.Body.ShiftHours);
        Assert.Equal(3m, report.Body.InShift.CostUsd);
        Assert.Equal(12m, report.Body.OffShift.CostUsd);
        Assert.Equal(1.5m, report.Body.CostPerShift.Value);
    }

    [Fact]
    public async Task A_window_that_starts_inside_a_midnight_shift_counts_it_once()
    {
        var json = """[{"days":"Mon-Fri","start":"22:00","end":"06:00"}]""";
        var report = await Service([], [Entry(AgentA, "UTC", json)]).BuildAsync(Request(Utc(2026, 12, 8), Utc(2026, 12, 9)), TestContext.Current.CancellationToken);

        Assert.Equal(2, report.Body.ShiftCount);
        Assert.Equal(8m, report.Body.ShiftHours); // Tue 00:00 to 06:00 and Tue 22:00 to Wed 00:00
    }

    [Fact]
    public async Task Spring_forward_shortens_the_shift_on_the_transition_day()
    {
        // Europe/London 2027-03-28: 01:00 UTC clocks go to 02:00. Shift 00:30 to 03:30 local is 00:30 to 02:30 UTC that day (2 h),
        // and the next day's shift opens at 23:30 UTC (BST), so 0.5 h of it is in the window.
        var json = """[{"days":"Sun,Mon","start":"00:30","end":"03:30"}]""";
        var rows = new[] { Row(AgentA, Utc(2027, 3, 28, 1), 3000), Row(AgentA, Utc(2027, 3, 28, 2), 5000), Row(AgentA, Utc(2027, 3, 28, 23), 7000) };
        var report = await Service(rows, [Entry(AgentA, "Europe/London", json)]).BuildAsync(Request(Utc(2027, 3, 28), Utc(2027, 3, 29)), TestContext.Current.CancellationToken);

        Assert.Equal(2, report.Body.ShiftCount);
        Assert.Equal(2.5m, report.Body.ShiftHours);
        Assert.Equal(3m + 2.5m + 3.5m, report.Body.InShift.CostUsd); // 01:00 hour all in, 02:00 hour half in (to 02:30), 23:00 hour half in
        Assert.Equal(2, report.Body.StraddlingHourRows);
    }

    [Fact]
    public async Task Fall_back_lengthens_the_shift_on_the_transition_day()
    {
        // Europe/London 2026-10-25: 02:00 BST goes back to 01:00 GMT. Shift 00:30 to 03:30 local runs 23:30 UTC (24th) to 03:30 UTC (25th).
        var json = """[{"days":"Sun","start":"00:30","end":"03:30"}]""";
        var report = await Service([], [Entry(AgentA, "Europe/London", json)]).BuildAsync(Request(Utc(2026, 10, 25), Utc(2026, 10, 26)), TestContext.Current.CancellationToken);

        Assert.Equal(1, report.Body.ShiftCount);
        Assert.Equal(3.5m, report.Body.ShiftHours); // clipped to the window start at 00:00 UTC; the full shift is 4 h
    }

    [Fact]
    public async Task Curfew_inside_a_shift_splits_it_in_two()
    {
        var shifts = """[{"days":"Mon","start":"09:00","end":"17:00"}]""";
        var report = await Service([], [Entry(AgentA, "UTC", shifts, """{"start":"12:00","end":"13:00"}""")]).BuildAsync(Request(Utc(2026, 12, 7), Utc(2026, 12, 8)), TestContext.Current.CancellationToken);

        Assert.Equal(2, report.Body.ShiftCount);
        Assert.Equal(7m, report.Body.ShiftHours);
    }

    [Fact]
    public async Task Empty_data_gives_an_explicit_empty_report()
    {
        var report = await Service([], []).BuildAsync(Request(Utc(2026, 12, 7), Utc(2026, 12, 8)), TestContext.Current.CancellationToken);

        Assert.True(report.IsEmpty);
        Assert.Equal(0, report.Body.ShiftCount);
        Assert.Equal(0m, report.Body.Total.Calls);
        Assert.Equal(0m, report.Body.Total.CostUsd);
        Assert.Null(report.Body.CostPerShift.Value);
        Assert.Contains(report.Notes, n => n.Contains("no rows", StringComparison.Ordinal));
        Assert.Equal("estimate", report.CostBasis);
        Assert.Equal("no price rows", report.CostBasisReason);
    }

    private static ShiftCostReportService TableService(UsageHourRow[] rows, params PriceEntry[] entries) =>
        Service(
            rows,
            [Entry(AgentA, "UTC", _weekdays)],
            prices: new PriceTableCostCalculator(
                new PriceTable("t", entries),
                new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Utc(2026, 12, 9)),
                staleDays: 30));

    private static PriceEntry Entry2(string model, string? source, DateOnly? confirmed) =>
        new("anthropic", model, new DateOnly(2026, 1, 1), 1m, 2m, sourceUrl: source, confirmedOn: confirmed);

    private static Task<ShiftCostReport> Build(ShiftCostReportService service) =>
        service.BuildAsync(Request(Utc(2026, 12, 7), Utc(2026, 12, 8)), TestContext.Current.CancellationToken).AsTask();

    [Fact]
    public async Task A_table_row_with_no_source_gives_an_estimate_with_that_reason()
    {
        var report = await Build(TableService([Row(AgentA, Utc(2026, 12, 7, 9), 1000)], Entry2("priced", null, null)));

        Assert.Equal("estimate", report.CostBasis);
        Assert.Equal("no source URL", report.CostBasisReason);
    }

    [Fact]
    public async Task A_sourced_row_confirmed_recently_gives_verified()
    {
        var report = await Build(TableService([Row(AgentA, Utc(2026, 12, 7, 9), 1000)], Entry2("priced", "https://example.test/p", new DateOnly(2026, 12, 1))));

        Assert.Equal("verified", report.CostBasis);
        Assert.Null(report.CostBasisReason);
    }

    [Fact]
    public async Task A_stale_confirmation_gives_an_estimate_with_the_stale_reason()
    {
        var report = await Build(TableService([Row(AgentA, Utc(2026, 12, 7, 9), 1000)], Entry2("priced", "https://example.test/p", new DateOnly(2026, 10, 1))));

        Assert.Equal("estimate", report.CostBasis);
        Assert.Equal("confirmed on 2026-10-01, stale after 30 days", report.CostBasisReason);
    }

    [Fact]
    public async Task One_unverified_row_among_verified_ones_gives_an_estimate_and_unpriced_rows_do_not_count()
    {
        var rows = new[]
        {
            Row(AgentA, Utc(2026, 12, 7, 9), 1000),
            Row(AgentA, Utc(2026, 12, 7, 10), 1000, model: "other"),
            Row(AgentA, Utc(2026, 12, 7, 11), 1000, model: "unlisted"),
        };
        var good = Entry2("priced", "https://example.test/p", new DateOnly(2026, 12, 1));
        var report = await Build(TableService(rows, good, Entry2("other", null, null)));

        Assert.Equal("estimate", report.CostBasis);
        Assert.Equal("no source URL", report.CostBasisReason);
        Assert.Equal(10m, report.Body.Total.UnpricedCalls);

        var verifiedOnly = await Build(TableService(rows, good, Entry2("other", "https://example.test/o", new DateOnly(2026, 12, 8))));
        Assert.Equal("verified", verifiedOnly.CostBasis);
    }

    [Fact]
    public async Task An_unpriced_model_gives_null_cost_and_is_labelled()
    {
        var rows = new[] { Row(AgentA, Utc(2026, 12, 7, 10), 1000, model: "mystery", estimated: 4) };
        var report = await Service(rows, [Entry(AgentA, "UTC", _weekdays)]).BuildAsync(Request(Utc(2026, 12, 7), Utc(2026, 12, 8)), TestContext.Current.CancellationToken);

        Assert.Null(report.Body.InShift.CostUsd);
        Assert.Null(report.Body.Total.CostUsd);
        Assert.Equal(10m, report.Body.InShift.UnpricedCalls);
        Assert.Equal(4m, report.Body.InShift.EstimatedCalls);
        Assert.Null(report.Body.CostPerShift.Value);
        Assert.NotNull(report.Body.CostPerShift.Reason);
        Assert.Contains(report.Notes, n => n.Contains("no price", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_partly_priced_bucket_keeps_the_priced_cost_and_marks_it_partial()
    {
        var rows = new[] { Row(AgentA, Utc(2026, 12, 7, 10), 1000), Row(AgentA, Utc(2026, 12, 7, 11), 5000, model: "mystery") };
        var report = await Service(rows, [Entry(AgentA, "UTC", _weekdays)]).BuildAsync(Request(Utc(2026, 12, 7), Utc(2026, 12, 8)), TestContext.Current.CancellationToken);

        Assert.Equal(1m, report.Body.InShift.CostUsd);
        Assert.Equal(10m, report.Body.InShift.UnpricedCalls);
        Assert.True(report.Body.CostPerShift.Partial);
    }

    [Fact]
    public async Task An_agent_with_no_schedule_is_reported_as_unscheduled()
    {
        var rows = new[] { Row(AgentB, Utc(2026, 12, 7, 10), 2000) };
        var report = await Service(rows, [Entry(AgentA, "UTC", _weekdays)]).BuildAsync(Request(Utc(2026, 12, 7), Utc(2026, 12, 8)), TestContext.Current.CancellationToken);

        Assert.Equal(2m, report.Body.Unscheduled.CostUsd);
        Assert.Equal(0m, report.Body.InShift.CostUsd);
        var b = report.Body.Agents.Single(a => a.AgentId == AgentB.ToString("D"));
        Assert.False(b.HasSchedule);
    }

    [Fact]
    public async Task Cost_per_accepted_item_is_unavailable_without_a_source_and_exact_with_one()
    {
        var rows = new[] { Row(AgentA, Utc(2026, 12, 7, 10), 6000) };
        var schedules = new[] { Entry(AgentA, "UTC", _weekdays) };
        var window = Request(Utc(2026, 12, 7), Utc(2026, 12, 8));

        var without = await Service(rows, schedules).BuildAsync(window, TestContext.Current.CancellationToken);
        Assert.Null(without.Body.CostPerAcceptedItem.Value);
        Assert.Contains("no accepted-item source", without.Body.CostPerAcceptedItem.Reason, StringComparison.Ordinal);

        var accepted = new FakeAccepted(new() { [AgentA.ToString("D")] = 3 });
        var with = await Service(rows, schedules, accepted).BuildAsync(window, TestContext.Current.CancellationToken);
        Assert.Equal(2m, with.Body.CostPerAcceptedItem.Value);

        var none = new FakeAccepted([]);
        var zero = await Service(rows, schedules, none).BuildAsync(window, TestContext.Current.CancellationToken);
        Assert.Null(zero.Body.CostPerAcceptedItem.Value);
        Assert.Equal("no accepted items in the window", zero.Body.CostPerAcceptedItem.Reason);
    }

    [Fact]
    public async Task A_window_that_is_not_on_the_hour_is_widened_to_whole_hours()
    {
        var report = await Service([], []).BuildAsync(Request(Utc(2026, 12, 7, 8, 40), Utc(2026, 12, 7, 10, 10)), TestContext.Current.CancellationToken);

        Assert.Equal(Utc(2026, 12, 7, 8), report.FromUtc);
        Assert.Equal(Utc(2026, 12, 7, 11), report.UntilUtc);
    }
}
