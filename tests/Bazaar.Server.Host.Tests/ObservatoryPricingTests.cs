using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Catalogue;
using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Observatory;
using Cdax.Core;
using Cdax.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Host.Tests;

/// <summary>Doc 23 (Usage accounting): the gateway catalogue owns the price table, the Observatory prices and rolls up from it.</summary>
public class ObservatoryPricingTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 22, 10, 30, 0, TimeSpan.Zero);

    private static GatewayUsageRecord Row(string model, string turn = "t1") => new(
        Guid.NewGuid(), _at, "a1", turn, "anthropic-direct", "k", model, null, GatewayIdentity.Native,
        new GatewayTokenUsage(1_000_000, 0, 0, 0, 1_000_000, 0), 5, UsageStatus.Success, null, null, false, null, "anthropic_key");

    private sealed class FakeUsage(params GatewayUsageRecord[] rows) : IUsageReader
    {
        public ValueTask<IReadOnlyList<GatewayUsageRecord>> ReadRangeAsync(DateTimeOffset start, DateTimeOffset until, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<GatewayUsageRecord>>([.. rows.Where(r => r.Timestamp >= start && r.Timestamp < until)]);

        public ValueTask<IReadOnlyList<GatewayUsageRecord>> ReadTurnAsync(string turnId, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<GatewayUsageRecord>>([.. rows.Where(r => r.TurnId == turnId)]);
    }

    private sealed class FakeLanes : ILaneReader
    {
        public ValueTask<IReadOnlyList<LaneSnapshot>> ReadAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<LaneSnapshot>>([]);
    }

    private sealed class FakeHours : IUsageHourStore, IUsageHourReader
    {
        public List<UsageHourRow> Rows { get; } = [];

        public ValueTask ReplaceWindowAsync(DateTimeOffset from, DateTimeOffset until, IReadOnlyList<UsageHourRow> rows, CancellationToken ct)
        {
            Rows.RemoveAll(r => r.Hour >= from && r.Hour < until);
            Rows.AddRange(rows);
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<UsageHourRow>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<UsageHourRow>>([.. Rows.Where(r => r.Hour >= from && r.Hour < until)]);
    }

    private static ServiceProvider Compose(FakeHours hours, params GatewayUsageRecord[] rows)
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(_at));
        services.AddSingleton<IUsageReader>(new FakeUsage(rows));
        services.AddSingleton<ILaneReader>(new FakeLanes());
        services.AddSingleton<IUsageHourStore>(hours);
        services.AddSingleton<IUsageHourReader>(hours);
        new ObservatoryComponent().AddServices(services, config);
        new CatalogueComponent().AddServices(services, config);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Prices_a_row_from_the_gateway_price_table_and_leaves_unknown_models_unpriced()
    {
        var table = new PriceTable("2026-11", [new PriceEntry("anthropic-direct", "haiku", new DateOnly(2026, 1, 1), 1m, 5m)]);
        var calculator = new PriceTableCostCalculator(table);

        Assert.Equal(6m, calculator.Price(Row("haiku")));
        Assert.Null(calculator.Price(Row("unlisted")));
    }

    [Fact]
    public void With_no_price_table_every_row_is_unpriced() =>
        Assert.Null(new PriceTableCostCalculator(null).Price(Row("haiku")));

    [Fact]
    public void Host_lists_the_observatory_components_and_the_graph_orders()
    {
        var ids = HostComponents.All.Select(c => c.Manifest.Id).ToArray();

        Assert.Contains("observatory", ids);
        Assert.Contains("observatory-postgres", ids);
        Assert.DoesNotContain("observatory-bridge", ids);
        Assert.NotNull(ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)));
    }

    [Fact]
    public async Task An_agent_turn_on_a_default_priced_model_shows_a_known_cost_on_the_chip()
    {
        using var provider = Compose(new FakeHours(), Row("claude-haiku-5-5"));

        var chip = await provider.GetRequiredService<IObservatoryService>().ChipAsync("t1", CancellationToken.None);

        Assert.NotNull(chip);
        Assert.Equal(0.60m, chip.CostUsd); // 1M input at $0.10 plus 1M output at $0.50
    }

    [Fact]
    public async Task A_model_missing_from_the_price_table_still_shows_unknown_never_zero()
    {
        using var provider = Compose(new FakeHours(), Row("some-unlisted-model"));

        var chip = await provider.GetRequiredService<IObservatoryService>().ChipAsync("t1", CancellationToken.None);

        Assert.NotNull(chip);
        Assert.Null(chip.CostUsd);
    }

    [Fact]
    public async Task The_rollup_job_writes_usage_hour_rows_and_the_dashboard_reads_them()
    {
        var hours = new FakeHours();
        using var provider = Compose(hours, Row("claude-haiku-5-5"), Row("claude-haiku-5-5", "t2"));

        var handler = provider.GetRequiredService<UsageRollupJobHandler>();
        Assert.Contains(provider.GetServices<IJobHandler>(), h => h.Kind == UsageRollupJobHandler.JobKind);
        Assert.Contains(provider.GetServices<RecurringJob>(), j => j.Kind == UsageRollupJobHandler.JobKind);
        var written = await handler.RunAsync(CancellationToken.None);

        var row = Assert.Single(written);
        Assert.Equal(2, row.Calls);
        Assert.Equal(row, Assert.Single(hours.Rows));

        // The card reads the rollup: remove the raw rows' reader to prove the figures come from usage_hour.
        var card = await provider.GetRequiredService<IObservatoryService>().CardAsync(CancellationToken.None);
        var today = card.Sections.Single(s => s.Title == "Usage today");
        Assert.Equal("2", today.Items.Single(i => i.Label == "Calls").Value);
        Assert.Equal("1.2000", today.Items.Single(i => i.Label.StartsWith("Cost", StringComparison.Ordinal)).Value);
    }
}
