using Bazaar.Server.Observatory;
using Bazaar.Server.OutcomeLedger.Abstractions;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Bazaar.Server.WorkLife.Reports.Tests.Fixtures;

namespace Bazaar.Server.WorkLife.Reports.Tests;

/// <summary>The ledger-backed adapters (doc 11 "Read side and consumers"; doc 09 WP11) on exact numbers, and the registration rule.</summary>
public sealed class OutcomeLedgerAdapterTests
{
    private sealed class FakeReader(OutcomeCounts counts) : IOutcomeLedgerReader
    {
        public IReadOnlyList<string>? LastAgents { get; private set; }

        public int Calls { get; private set; }

        public ValueTask<OutcomeCounts> CountsAsync(IReadOnlyList<string>? agentIds, DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
        {
            Calls++;
            LastAgents = agentIds;
            return ValueTask.FromResult(counts);
        }
    }

    private static readonly DateTimeOffset _from = Utc(2026, 12, 7);
    private static readonly DateTimeOffset _until = Utc(2026, 12, 8);

    [Fact]
    public async Task Accepted_items_are_the_accepted_prs_for_the_given_agents()
    {
        var reader = new FakeReader(new OutcomeCounts(7, 2, 1, 10, 9));
        var source = new OutcomeLedgerAcceptedItemSource(reader);

        Assert.Equal(7, await source.CountAcceptedAsync(["a", "b"], _from, _until, TestContext.Current.CancellationToken));
        Assert.Equal(["a", "b"], reader.LastAgents);
        Assert.Equal(0, await source.CountAcceptedAsync([], _from, _until, TestContext.Current.CancellationToken));
        Assert.Equal(1, reader.Calls); // an empty list never means "all agents"
    }

    [Fact]
    public async Task Guardrail_rates_are_exact()
    {
        var source = new OutcomeLedgerGuardrailSource(new FakeReader(new OutcomeCounts(8, 2, 2, 10, 9)));

        var reading = await source.ReadAsync(["a"], _from, _until, TestContext.Current.CancellationToken);

        Assert.Equal(0.9, reading.CiPassRate);
        Assert.Equal(0.25, reading.RevertRate);       // 2 reverted / 8 accepted
        Assert.Equal(0.2, reading.OwnerRejectionRate); // 2 / (8 + 2)
    }

    [Fact]
    public async Task A_zero_denominator_gives_null()
    {
        var none = await new OutcomeLedgerGuardrailSource(new FakeReader(new OutcomeCounts(0, 0, 0, 0, 0)))
            .ReadAsync(["a"], _from, _until, TestContext.Current.CancellationToken);
        Assert.Equal(new GuardrailReading(null, null, null), none);

        // Rejections but no accepts: rejection rate is 1, revert rate has no denominator.
        var rejectOnly = await new OutcomeLedgerGuardrailSource(new FakeReader(new OutcomeCounts(0, 3, 1, 4, 0)))
            .ReadAsync(["a"], _from, _until, TestContext.Current.CancellationToken);
        Assert.Equal(new GuardrailReading(0.0, null, 1.0), rejectOnly);

        var empty = await new OutcomeLedgerGuardrailSource(new FakeReader(new OutcomeCounts(5, 5, 5, 5, 5)))
            .ReadAsync([], _from, _until, TestContext.Current.CancellationToken);
        Assert.Equal(new GuardrailReading(null, null, null), empty);
    }

    private static ServiceProvider Build(IOutcomeLedgerReader? reader)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IUsageHourReader>(new FakeHours(Row(AgentA, Utc(2026, 12, 7, 10), 6000)));
        services.AddSingleton<IUsageCostCalculator>(new FakePrices());
        services.AddSingleton<IAgentScheduleSource>(new FakeSchedules(Entry(AgentA, "UTC", """[{"days":"Mon-Fri","start":"09:00","end":"17:00"}]""")));
        if (reader is not null)
        {
            services.AddSingleton(reader);
        }

        new WorkLifeReportsComponent().AddServices(services, new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Without_a_reader_the_ports_stay_unregistered_and_the_report_says_unavailable()
    {
        using var provider = Build(null);

        Assert.Null(provider.GetService<IAcceptedItemSource>());
        Assert.Null(provider.GetService<IGuardrailSource>());
        var report = await provider.GetRequiredService<ShiftCostReportService>()
            .BuildAsync(new ShiftCostRequest(_from, _until, null, []), TestContext.Current.CancellationToken);
        Assert.Null(report.Body.CostPerAcceptedItem.Value);
        Assert.Contains("no accepted-item source", report.Body.CostPerAcceptedItem.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_a_reader_the_report_uses_it_and_the_ports_stay_unregistered_in_the_container()
    {
        var reader = new FakeReader(new OutcomeCounts(3, 0, 0, 0, 0));
        using var provider = Build(reader);

        var report = await provider.GetRequiredService<ShiftCostReportService>()
            .BuildAsync(new ShiftCostRequest(_from, _until, null, []), TestContext.Current.CancellationToken);

        Assert.Equal(2m, report.Body.CostPerAcceptedItem.Value); // 6 USD over 3 accepted PRs
        Assert.Null(provider.GetService<IAcceptedItemSource>());
    }
}
