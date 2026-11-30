using Bazaar.Server.Alerts;
using Cdax.Kodo.Responder;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Kodo.Tests;

public sealed class KodoAlertWiringTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Recording : IAlertPublisher
    {
        public List<AlertPublication> Published { get; } = [];

        public List<(string Fingerprint, string Producer)> Resolved { get; } = [];

        public ValueTask<AlertPublishResult?> PublishAsync(AlertPublication publication, CancellationToken ct = default)
        {
            Published.Add(publication);
            return ValueTask.FromResult<AlertPublishResult?>(null);
        }

        public ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default)
        {
            Resolved.Add((fingerprint, producer));
            return ValueTask.CompletedTask;
        }
    }

    private static (KodoAlertService Service, Recording Alerts) Compose(FakeTimeProvider time)
    {
        var alerts = new Recording();
        IAlertChannel[] channels = [new KodoAlertChannel(alerts)];
        var router = new AlertRouter(KodoAlertRouting.OptionsFor(new KodoServerOptions(), channels.Select(c => c.Kind)), time);
        return (new KodoAlertService(router, new AlertDispatcher(router, channels), NullLogger<KodoAlertService>.Instance), alerts);
    }

    private static KodoAlert Critical(FakeTimeProvider time) =>
        new("disk.db:data", "host", AlertSeverity.Critical, "disk_usage", time.GetUtcNow(), new Dictionary<string, string>());

    [Fact]
    public async Task A_state_change_reaches_the_alert_module_and_recovery_resolves_it()
    {
        var time = Make.Clock();
        var readings = new FakeReadings();
        var (service, alerts) = Compose(time);
        using var monitor = Make.Monitor(readings, time, alerts: service);
        await monitor.RunCycleAsync(Ct);
        Assert.Empty(alerts.Published);

        readings.DiskUsedPercent = 97;
        time.Advance(TimeSpan.FromMinutes(1));
        await monitor.RunCycleAsync(Ct);

        var published = Assert.Single(alerts.Published);
        Assert.Equal("kodo", published.Producer);
        Assert.Equal("red", published.TierKey);
        Assert.Equal("kodo.state", published.Kind);
        Assert.Equal(KodoAlerts.StateFingerprint, published.Fingerprint);

        readings.DiskUsedPercent = 40;
        time.Advance(TimeSpan.FromMinutes(1));
        await monitor.RunCycleAsync(Ct);
        time.Advance(TimeSpan.FromMinutes(1));
        await monitor.RunCycleAsync(Ct);
        time.Advance(TimeSpan.FromMinutes(5));
        await monitor.RunCycleAsync(Ct);

        Assert.Contains(alerts.Resolved, r => r.Fingerprint == KodoAlerts.StateFingerprint && r.Producer == "kodo");
    }

    [Fact]
    public async Task A_critical_alert_nobody_acknowledges_is_routed_again_on_escalation()
    {
        var time = Make.Clock();
        var (service, alerts) = Compose(time);

        await service.RaiseAsync(Critical(time), Ct);
        Assert.Single(alerts.Published);

        time.Advance(TimeSpan.FromMinutes(16));
        await service.TickAsync(Ct);

        Assert.Equal(2, alerts.Published.Count);
    }

    [Fact]
    public async Task An_acknowledgement_in_the_alert_module_stops_the_escalation()
    {
        var time = Make.Clock();
        var (service, alerts) = Compose(time);
        await service.RaiseAsync(Critical(time), Ct);

        var record = new AlertRecord(Guid.NewGuid(), "kodo", "kodo.host", "disk.db:data", "red", AlertState.Acknowledged, "kodo-alert:a1",
            new Dictionary<string, string>(), AlertSourceTrust.Clean, "owner", null, time.GetUtcNow(), null, null, null, null, null, null, 0, time.GetUtcNow());
        await new KodoAlertAcknowledgeSubscriber(new ServiceProviderStub(service)).OnAlertChangedAsync(
            record, new AlertEvent(record.AlertId, "acknowledged", AlertActorKind.Human, "owner", time.GetUtcNow(), null), Ct);

        time.Advance(TimeSpan.FromMinutes(16));
        await service.TickAsync(Ct);

        Assert.Single(alerts.Published);
    }

    [Fact]
    public void Channels_without_an_implementation_are_left_out_but_the_client_stays()
    {
        var options = KodoAlertRouting.OptionsFor(new KodoServerOptions(), [AlertChannelKind.InClient]);

        Assert.All(options.Channels.Values, kinds => Assert.Equal([AlertChannelKind.InClient], kinds));
        Assert.Equal(TimeSpan.FromMinutes(15), options.CriticalEscalation);
        options.Validate();
    }

    [Fact]
    public async Task A_failing_channel_never_throws_into_the_caller()
    {
        var time = Make.Clock();
        var router = new AlertRouter(new AlertOptions(), time);
        var service = new KodoAlertService(router, new AlertDispatcher(router, [new ThrowingChannel()]), NullLogger<KodoAlertService>.Instance);

        var result = await service.RaiseAsync(
            new KodoAlert("f:1", "host", AlertSeverity.Info, "r1", time.GetUtcNow(), new Dictionary<string, string>()), Ct);

        Assert.NotNull(result);
    }

    private sealed class ThrowingChannel : IAlertChannel
    {
        public AlertChannelKind Kind => AlertChannelKind.InClient;

        public ValueTask<AlertSendOutcome> SendAsync(AlertDelivery delivery, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("down");
    }

    private sealed class ServiceProviderStub(KodoAlertService service) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(KodoAlertService) ? service : null;
    }
}
