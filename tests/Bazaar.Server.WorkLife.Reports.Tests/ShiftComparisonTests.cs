using static Bazaar.Server.WorkLife.Reports.Tests.Fixtures;

namespace Bazaar.Server.WorkLife.Reports.Tests;

/// <summary>The doc 09 decision rule around the 20 percent bar (<c>schedule.shift_cost_bar_pct</c>).</summary>
public sealed class ShiftComparisonTests
{
    private const string _weekdays = """[{"days":"Mon-Fri","start":"09:00","end":"17:00"}]""";
    private static readonly string _a = AgentA.ToString("D");
    private static readonly string _b = AgentB.ToString("D");

    /// <summary>Control (agent A) spends 100 USD for 10 items; the shift arm (agent B) spends <paramref name="shiftArmCost"/> for 10 items.</summary>
    private static async Task<ShiftCostReport> RunAsync(long shiftArmTokens, IGuardrailSource? guardrails = null, string shiftArmModel = "priced", int acceptedB = 10)
    {
        var rows = new[] { Row(AgentA, Utc(2026, 12, 7, 10), 100_000), Row(AgentB, Utc(2026, 12, 7, 10), shiftArmTokens, model: shiftArmModel) };
        var schedules = new[] { Entry(AgentA, "UTC", """[{"days":"Mon-Sun","start":"00:00","end":"23:59"}]"""), Entry(AgentB, "UTC", _weekdays) };
        var accepted = new FakeAccepted(new() { [_a] = 10, [_b] = acceptedB });
        var request = new ShiftCostRequest(Utc(2026, 12, 7), Utc(2026, 12, 8), null,
            [new ShiftArmRequest("always-on", [_a]), new ShiftArmRequest("shifts", [_b])]);
        return await Service(rows, schedules, accepted, guardrails).BuildAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Exactly_the_bar_passes()
    {
        var report = await RunAsync(80_000); // 8 USD per item against 10: a 20 percent drop

        Assert.Equal("passes", report.Comparison!.Verdict);
        Assert.Equal(20m, report.Comparison.CostPerAcceptedItemDropPct);
        Assert.Equal(20, report.Comparison.CostBarPct);
    }

    [Fact]
    public async Task Just_under_the_bar_fails()
    {
        var report = await RunAsync(80_100); // 19.9 percent

        Assert.Equal("fails", report.Comparison!.Verdict);
        Assert.Equal(19.9m, report.Comparison.CostPerAcceptedItemDropPct);
    }

    [Fact]
    public async Task A_worse_guardrail_fails_even_with_a_large_drop()
    {
        var guardrails = new FakeGuardrails(new()
        {
            [_a] = new GuardrailReading(0.9, 0.02, 0.1),
            [_b] = new GuardrailReading(0.9, 0.10, 0.1),
        });
        var report = await RunAsync(50_000, guardrails);

        Assert.Equal("fails", report.Comparison!.Verdict);
        Assert.Equal("worse", report.Comparison.Guardrails.Single(g => g.Name == "revert_rate").Status);
        Assert.Equal("flat", report.Comparison.Guardrails.Single(g => g.Name == "ci_pass_rate").Status);
    }

    [Fact]
    public async Task Flat_guardrails_and_a_large_drop_pass_and_unmeasured_guardrails_are_named()
    {
        var withGuardrails = await RunAsync(50_000, new FakeGuardrails(new()
        {
            [_a] = new GuardrailReading(0.9, 0.02, 0.1),
            [_b] = new GuardrailReading(0.89, 0.02, 0.1),
        }));
        Assert.Equal("passes", withGuardrails.Comparison!.Verdict);
        Assert.DoesNotContain("not measured: ci", withGuardrails.Comparison.Reason, StringComparison.Ordinal);

        var without = await RunAsync(50_000);
        Assert.Equal("passes", without.Comparison!.Verdict);
        Assert.Contains("ci_pass_rate", without.Comparison.Reason, StringComparison.Ordinal);
        Assert.Contains(without.Notes, n => n.Contains("no guardrail source", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Missing_outcomes_or_unpriced_calls_are_inconclusive()
    {
        var noItems = await RunAsync(50_000, acceptedB: 0);
        Assert.Equal("inconclusive", noItems.Comparison!.Verdict);

        var unpriced = await RunAsync(50_000, shiftArmModel: "mystery");
        Assert.Equal("inconclusive", unpriced.Comparison!.Verdict);
    }

    [Fact]
    public async Task Cost_per_shift_is_reported_for_each_arm()
    {
        var report = await RunAsync(80_000);

        Assert.Equal(2, report.Arms.Count);
        Assert.Equal(80m, report.Arms[1].Body.CostPerShift.Value);
        Assert.Contains(report.Arms[1].ShiftConfigs, c => c.StartsWith("UTC ", StringComparison.Ordinal));
        Assert.Equal(100m, report.Arms[0].Body.Total.CostUsd);
    }

    [Fact]
    public async Task No_arms_means_no_comparison()
    {
        var report = await Service([], []).BuildAsync(new ShiftCostRequest(Utc(2026, 12, 7), Utc(2026, 12, 8), null, []), TestContext.Current.CancellationToken);

        Assert.Null(report.Comparison);
        Assert.Empty(report.Arms);
    }
}
