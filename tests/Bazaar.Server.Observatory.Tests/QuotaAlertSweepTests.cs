using Bazaar.Contracts.Gateway;
using Bazaar.Server.Alerts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Observatory.Tests;

public class QuotaAlertSweepTests
{
    private sealed class FakeLanes(params LaneSnapshot[] lanes) : ILaneReader
    {
        public LaneSnapshot[] Lanes { get; set; } = lanes;

        public ValueTask<IReadOnlyList<LaneSnapshot>> ReadAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<LaneSnapshot>>(Lanes);
    }

    private sealed class FakeUsage : IUsageReader
    {
        public ValueTask<IReadOnlyList<GatewayUsageRecord>> ReadRangeAsync(DateTimeOffset start, DateTimeOffset until, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<GatewayUsageRecord>>([]);

        public ValueTask<IReadOnlyList<GatewayUsageRecord>> ReadTurnAsync(string turnId, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<GatewayUsageRecord>>([]);
    }

    private sealed class NoPrices : IUsageCostCalculator
    {
        public decimal? Price(GatewayUsageRecord record) => null;
    }

    private sealed class RecordingPublisher : IAlertPublisher
    {
        public List<AlertPublication> Published { get; } = [];

        public List<(string Fingerprint, string Producer)> Resolved { get; } = [];

        public bool Throw { get; set; }

        public ValueTask<AlertPublishResult?> PublishAsync(AlertPublication publication, CancellationToken ct = default)
        {
            if (Throw)
            {
                throw new InvalidOperationException("store down");
            }

            Published.Add(publication);
            return ValueTask.FromResult<AlertPublishResult?>(null);
        }

        public ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default)
        {
            Resolved.Add((fingerprint, producer));
            return ValueTask.CompletedTask;
        }
    }

    private static LaneSnapshot Lane(string provider, QuotaState state, long? remaining = 90, long? limit = 100) =>
        new(provider, "haiku", state, null, remaining, limit, null, null, null, null);

    private static QuotaAlertSweep Sweep(FakeLanes lanes, IAlertPublisher? publisher) =>
        new(new ObservatoryService(new FakeUsage(), new NoPrices(), lanes, new ObservatoryOptions(), new FakeTimeProvider()), publisher);

    [Fact]
    public async Task Near_limit_publishes_yellow_with_ids_only()
    {
        var publisher = new RecordingPublisher();
        var sweep = Sweep(new FakeLanes(Lane("anthropic", QuotaState.Available, 10, 100)), publisher);

        var raised = await sweep.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, raised);
        var p = Assert.Single(publisher.Published);
        Assert.Equal("quota", p.Producer);
        Assert.Equal("quota.near:anthropic:haiku", p.Fingerprint);
        Assert.Equal("yellow", p.TierKey);
        Assert.Equal(["model_class", "provider", "state"], p.PayloadIds.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(QuotaState.DailyExhausted)]
    [InlineData(QuotaState.SpendCapped)]
    public async Task Exhausted_lane_publishes_red(QuotaState state)
    {
        var publisher = new RecordingPublisher();

        await Sweep(new FakeLanes(Lane("anthropic", state)), publisher).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal("red", Assert.Single(publisher.Published).TierKey);
    }

    [Fact]
    public async Task Zero_remaining_publishes_red()
    {
        var publisher = new RecordingPublisher();

        await Sweep(new FakeLanes(Lane("anthropic", QuotaState.Available, 0, 100)), publisher).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal("red", Assert.Single(publisher.Published).TierKey);
    }

    [Fact]
    public async Task Lane_back_under_resolves_the_alert()
    {
        var publisher = new RecordingPublisher();
        var lanes = new FakeLanes(Lane("anthropic", QuotaState.Available, 5, 100));
        var sweep = Sweep(lanes, publisher);
        await sweep.RunAsync(TestContext.Current.CancellationToken);

        lanes.Lanes = [Lane("anthropic", QuotaState.Available, 80, 100)];
        var raised = await sweep.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, raised);
        Assert.Single(publisher.Published);
        Assert.Equal(("quota.near:anthropic:haiku", "quota"), Assert.Single(publisher.Resolved));
    }

    [Fact]
    public async Task Without_a_publisher_the_sweep_does_nothing()
    {
        var raised = await Sweep(new FakeLanes(Lane("anthropic", QuotaState.DailyExhausted)), null).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task A_failing_publisher_never_escapes_and_later_lanes_still_run()
    {
        var publisher = new RecordingPublisher { Throw = true };

        var raised = await Sweep(new FakeLanes(Lane("a", QuotaState.DailyExhausted), Lane("b", QuotaState.DailyExhausted)), publisher).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task Component_declares_alerts_and_jobs_as_soft_dependencies_and_registers_the_job()
    {
        Assert.Contains("alerts", ObservatoryComponent.ManifestDefinition.SoftDependsOn ?? []);
        Assert.Contains("jobs", ObservatoryComponent.ManifestDefinition.SoftDependsOn ?? []);

        var services = new ServiceCollection();
        services.AddSingleton<IUsageReader>(new FakeUsage());
        services.AddSingleton<ILaneReader>(new FakeLanes());
        new ObservatoryComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.Contains(services, d => d.ServiceType == typeof(Cdax.Jobs.IJobHandler));
        Assert.Contains(provider.GetServices<Cdax.Jobs.RecurringJob>(), j => j.Kind == QuotaAlertJobHandler.JobKind);
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService));
        Assert.Equal(0, await provider.GetRequiredService<QuotaAlertSweep>().RunAsync(TestContext.Current.CancellationToken));
    }
}
