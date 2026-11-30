using Cdax.Kodo.Responder;
using Cdax.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Kodo.Tests;

public sealed class KodoPushAlertChannelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeWake(string id, bool fail = false) : IWakeChannel
    {
        public ChannelId Id { get; } = new(id);

        public ChannelKind Kind { get; } = new("wake");

        public List<WakeRequest> Sent { get; } = [];

        public Task<DeliveryReceipt> WakeAsync(WakeRequest request, CancellationToken ct)
        {
            if (fail)
            {
                throw new DeliveryFailedException(new DeliveryFailure(request.Key, "down", Retryable: true, RetryAfter: null));
            }

            Sent.Add(request);
            return Task.FromResult(new DeliveryReceipt(request.Key, "m-1", AlreadySent: false));
        }
    }

    private sealed class Targets(params OwnerWakeTarget[] devices) : IOwnerWakeTargets
    {
        public ValueTask<IReadOnlyList<OwnerWakeTarget>> ListAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<OwnerWakeTarget>>(devices);
    }

    private static AlertDelivery Delivery(string deliveryId = "d-1") =>
        new(deliveryId, "a-1", AlertChannelKind.Push, "owner", AlertSeverity.Critical,
            new AlertPayload("alert", "a-1", DateTimeOffset.UnixEpoch, new Dictionary<string, string> { ["alert_id"] = "a-1" }),
            default, 0);

    [Fact]
    public async Task A_delivery_wakes_each_owner_device_with_a_content_free_kind()
    {
        var fcm = new FakeWake("fcm");
        var up = new FakeWake("up");
        var registry = new NotificationChannelRegistry();
        registry.Register(fcm);
        registry.Register(up);
        var channel = new KodoPushAlertChannel(registry, new Targets(new OwnerWakeTarget("fcm", "tok-1"), new OwnerWakeTarget("up", "tok-2")));

        Assert.Equal(AlertChannelKind.Push, channel.Kind);
        Assert.Equal(AlertSendOutcome.Sent, await channel.SendAsync(Delivery(), Ct));

        var a = Assert.Single(fcm.Sent);
        Assert.Equal("tok-1", a.Recipient);
        Assert.Equal(KodoPushAlertChannel.WakeKindToken, a.Kind.Value);
        Assert.DoesNotContain("tok-1", a.Key, StringComparison.Ordinal);
        Assert.Single(up.Sent);
    }

    [Fact]
    public async Task A_repeated_delivery_wakes_nothing_twice()
    {
        var fcm = new FakeWake("fcm");
        var registry = new NotificationChannelRegistry();
        registry.Register(fcm);
        var channel = new KodoPushAlertChannel(registry, new Targets(new OwnerWakeTarget("fcm", "tok-1")));

        await channel.SendAsync(Delivery(), Ct);
        Assert.Equal(AlertSendOutcome.Sent, await channel.SendAsync(Delivery(), Ct));
        Assert.Single(fcm.Sent);
    }

    [Fact]
    public async Task No_registered_device_is_a_quiet_success()
    {
        var channel = new KodoPushAlertChannel(new NotificationChannelRegistry(), new Targets());
        Assert.Equal(AlertSendOutcome.Sent, await channel.SendAsync(Delivery(), Ct));
    }

    [Fact]
    public async Task One_working_device_is_enough_and_all_failing_is_a_failure()
    {
        var good = new FakeWake("good");
        var bad = new FakeWake("bad", fail: true);
        var registry = new NotificationChannelRegistry();
        registry.Register(good);
        registry.Register(bad);

        var mixed = new KodoPushAlertChannel(registry, new Targets(new OwnerWakeTarget("bad", "t1"), new OwnerWakeTarget("good", "t2")));
        Assert.Equal(AlertSendOutcome.Sent, await mixed.SendAsync(Delivery(), Ct));

        var allBad = new KodoPushAlertChannel(registry, new Targets(new OwnerWakeTarget("bad", "t1"), new OwnerWakeTarget("missing", "t3")));
        Assert.Equal(AlertSendOutcome.Failed, await allBad.SendAsync(Delivery("d-2"), Ct));
    }

    [Fact]
    public void Push_is_routed_only_when_the_registry_and_the_target_source_exist()
    {
        var options = new KodoServerOptions();

        var bare = new ServiceCollection().BuildServiceProvider();
        var without = KodoAlertRouting.OptionsFor(options, KodoAlertChannels.Resolve(bare).Select(c => c.Kind));
        Assert.DoesNotContain(AlertChannelKind.Push, without.Channels.Values.SelectMany(v => v));

        var services = new ServiceCollection();
        services.AddSingleton<INotificationChannelRegistry>(new NotificationChannelRegistry());
        services.AddSingleton<IOwnerWakeTargets>(new Targets());
        var provider = services.BuildServiceProvider();
        var channels = KodoAlertChannels.Resolve(provider);
        Assert.Contains(channels, c => c.Kind == AlertChannelKind.Push);
        var with = KodoAlertRouting.OptionsFor(options, channels.Select(c => c.Kind));
        Assert.Contains(AlertChannelKind.Push, with.Channels[AlertSeverity.Critical]);

        var registryOnly = new ServiceCollection();
        registryOnly.AddSingleton<INotificationChannelRegistry>(new NotificationChannelRegistry());
        Assert.DoesNotContain(KodoAlertChannels.Resolve(registryOnly.BuildServiceProvider()), c => c.Kind == AlertChannelKind.Push);
    }
}
