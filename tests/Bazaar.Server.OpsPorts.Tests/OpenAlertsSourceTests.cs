using Bazaar.Client.Tui.Dashboard;
using Bazaar.Server.Alerts;
using Bazaar.Server.OpsPorts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OpsPorts.Tests;

public class OpenAlertsSourceTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static AlertRecord Record(string tier, AlertState state, string kind = "kodo.state", int minutesAgo = 5) =>
        new(Guid.NewGuid(), "kodo", kind, "fp-" + Guid.NewGuid().ToString("N"), tier, state, "ref", new Dictionary<string, string>(),
            AlertSourceTrust.Clean, "owner", null, _now.AddMinutes(-minutesAgo), null, null, null, null, null, null, 0, _now);

    private sealed class FakeStore(params AlertRecord[] live) : IAlertStore
    {
        public ValueTask<AlertRecord?> FindOpenByFingerprintAsync(string fingerprint, CancellationToken ct = default) => ValueTask.FromResult<AlertRecord?>(null);

        public ValueTask<AlertRecord?> GetAsync(Guid alertId, CancellationToken ct = default) => ValueTask.FromResult<AlertRecord?>(null);

        public ValueTask SaveAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default) => ValueTask.CompletedTask;

        public ValueTask<IReadOnlyList<AlertRecord>> ListLiveAsync(int limit, CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlyList<AlertRecord>>([.. live.Take(limit)]);

        public ValueTask<IReadOnlyList<AlertEvent>> ListEventsAsync(Guid alertId, CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlyList<AlertEvent>>([]);
    }

    [Fact]
    public async Task Only_open_alerts_are_listed_most_urgent_first_with_tier_names_and_ranks()
    {
        var source = new StoreOpsAlertSource(
            new FakeStore(Record("green", AlertState.Open), Record("red", AlertState.Open), Record("red", AlertState.Acknowledged), Record("yellow", AlertState.Snoozed)),
            AlertTierRegistry.Default);

        var alerts = await source.ReadOpenAsync(50);

        Assert.Equal(["Red", "Green"], alerts.Select(a => a.TierName));
        Assert.Equal([3, 1], alerts.Select(a => a.TierRank));
        Assert.All(alerts, a => Assert.Equal(3, a.TopRank));
    }

    [Fact]
    public async Task An_unknown_tier_key_shows_as_itself_and_never_reads_as_green()
    {
        var source = new StoreOpsAlertSource(new FakeStore(Record("purple", AlertState.Open)), AlertTierRegistry.Default);

        var alert = Assert.Single(await source.ReadOpenAsync(50));

        Assert.Equal("purple", alert.TierName);
        Assert.InRange(alert.TierRank, 2, alert.TopRank - 1);
    }

    [Fact]
    public async Task The_component_registers_the_store_source_only_when_the_alert_store_is_composed()
    {
        static ServiceProvider Build(bool withStore)
        {
            var services = new ServiceCollection();
            services.AddSingleton(TimeProvider.System);
            if (withStore)
            {
                services.AddSingleton<IAlertStore>(new FakeStore(Record("red", AlertState.Open)));
            }

            new OpsPortsComponent().AddServices(services, new ConfigurationBuilder().Build());
            return services.BuildServiceProvider();
        }

        using var with = Build(withStore: true);
        using var without = Build(withStore: false);

        Assert.IsType<StoreOpsAlertSource>(with.GetRequiredService<IOpsAlertSource>());
        Assert.IsType<NoOpsAlertSource>(without.GetRequiredService<IOpsAlertSource>());
        Assert.Empty(await without.GetRequiredService<IOpsAlertSource>().ReadOpenAsync(10));
        Assert.Contains("alerts", OpsPortsComponent.ManifestDefinition.SoftDependsOn ?? []);
    }
}
