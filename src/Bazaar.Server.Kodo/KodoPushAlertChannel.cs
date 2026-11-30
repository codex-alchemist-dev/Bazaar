using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Kodo;
using Cdax.Kodo.Responder;
using Cdax.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Kodo;

/// <summary>
/// Kodo's push alert channel (doc 46 section 16.1, doc 94 "Alert delivery recipient" [PROPOSED], doc 96 section 2 row 1). It wakes the
/// owner's devices through the Notifications registry. A wake is content-free: the sender carries the wake kind <see cref="WakeKindToken"/>
/// only, so no alert id, text or token travels on the push itself. The client then fetches the alert over its authenticated connection.
/// The alert id lives only in the idempotency key, which never leaves the server. With no registered device nothing is sent and the
/// delivery counts as sent, so an owner without push never trips the channel's breaker.
/// </summary>
public sealed class KodoPushAlertChannel(INotificationChannelRegistry registry, IOwnerWakeTargets targets) : IAlertChannel
{
    /// <summary>The wake kind token every Kodo push alert carries.</summary>
    public const string WakeKindToken = "alert";

    public AlertChannelKind Kind => AlertChannelKind.Push;

    public async ValueTask<AlertSendOutcome> SendAsync(AlertDelivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        try
        {
            IReadOnlyList<OwnerWakeTarget> devices = await targets.ListAsync(cancellationToken).ConfigureAwait(false);
            if (devices.Count == 0)
            {
                return AlertSendOutcome.Sent;
            }

            bool any = false;
            foreach (OwnerWakeTarget device in devices)
            {
                if (string.IsNullOrWhiteSpace(device.ChannelId) || string.IsNullOrWhiteSpace(device.Token))
                {
                    continue;
                }

                try
                {
                    DeliveryAttempt attempt = await registry.TryWakeAsync(
                        new WakeRequest(KeyFor(delivery, device), new ChannelId(device.ChannelId), device.Token, new WakeKind(WakeKindToken)),
                        cancellationToken).ConfigureAwait(false);
                    any |= attempt.Receipt is not null;
                }
                catch (Exception ex) when (ex is ChannelNotFoundException or ChannelMismatchException)
                {
                    _ = ex; // this device's sender is not composed; the others may still work
                }
            }

            return any ? AlertSendOutcome.Sent : AlertSendOutcome.Failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex; // Kodo's channel breaker counts the failure
            return AlertSendOutcome.Failed;
        }
    }

    // One key per delivery and device: a retried delivery sends nothing twice. The token is hashed so it never sits in a receipt key.
    private static string KeyFor(AlertDelivery delivery, OwnerWakeTarget device) =>
        $"kodo-alert:{delivery.DeliveryId}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device.Token)))[..16]}";
}

/// <summary>Collects the alert channels that really exist on this install, so the router is told only about those.</summary>
public static class KodoAlertChannels
{
    /// <summary>
    /// The registered channels, plus the push channel when both the Notifications registry and an <see cref="IOwnerWakeTargets"/> source
    /// are composed. Without either, push is simply absent: no channel, no breaker failures, and <see cref="KodoAlertRouting"/> drops it.
    /// </summary>
    public static IReadOnlyList<IAlertChannel> Resolve(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        List<IAlertChannel> channels = [.. services.GetServices<IAlertChannel>()];
        if (!channels.Any(c => c.Kind == AlertChannelKind.Push)
            && services.GetService<INotificationChannelRegistry>() is { } registry
            && services.GetService<IOwnerWakeTargets>() is { } targets)
        {
            channels.Add(new KodoPushAlertChannel(registry, targets));
        }

        return channels;
    }
}
