using System.Security.Cryptography;
using System.Text;
using Cdax.Notifications;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Alerts;

/// <summary>
/// Delivers alert reminders through the Notifications module's channel registry (docs/design/96 section 6, docs/design/94). For each
/// reminder line it takes the channels the tiers' policies name (<c>alerts.policy.&lt;tier&gt;.channels</c>), skips the reserved
/// tokens (<c>in_client</c> and <c>gc</c> are other sinks' work) and any channel the registry does not hold, and sends to each
/// recipient the operator configured for that channel (<c>alerts.notify.recipients</c>). A channel with no recipient is skipped.
/// </summary>
/// <remarks>
/// Content-free: a text channel gets tier keys, kind tokens and alert ids only, never a subject, a title or producer text. A wake
/// channel gets the bare wake kind <see cref="WakeKindToken"/>, which red alerts reuse from the opt-in quota wake until the owner
/// answers doc 96 open question 3. A hard-tainted alert marks the notice as externally sourced, so a channel behind the outbound
/// gate (doc 22) refuses it rather than this module clearing the mark. The registry owns idempotency, rate limits and breakers.
/// One failing channel never stops the others. Registered only when a registry exists, so without Notifications it is a no-op.
/// </remarks>
public sealed class NotificationChannelReminderSink(
    INotificationChannelRegistry registry,
    IAlertPolicyProvider policies,
    ILogger<NotificationChannelReminderSink>? logger = null) : IAlertReminderSink
{
    /// <summary>The bare wake kind a wake channel carries for an alert. An open token, owned by Bazaar's wake vocabulary (doc 02, C41).</summary>
    public const string WakeKindToken = "quota";

    private const int _maxIdsInText = 20;

    private static readonly HashSet<string> _reserved = new(StringComparer.Ordinal) { AlertDefaultPolicies.InClient, AlertDefaultPolicies.Gc };

    public async ValueTask DeliverAsync(AlertReminderLine line, IReadOnlyList<AlertRecord> alerts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(alerts);
        if (alerts.Count == 0)
        {
            return;
        }

        var wanted = alerts
            .SelectMany(a => (policies.PolicyFor(a.TierKey).Channels ?? []).Where(c => !_reserved.Contains(c)).Select(c => (Channel: c, Alert: a)))
            .GroupBy(p => p.Channel, p => p.Alert, StringComparer.Ordinal);
        var held = registry.List().ToDictionary(c => c.Id.Value, StringComparer.Ordinal);

        foreach (var group in wanted.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            if (!held.TryGetValue(group.Key, out var channel) || policies.RecipientsFor(group.Key) is not { Count: > 0 } recipients)
            {
                continue;
            }

            var due = group.OrderBy(a => a.AlertId).ToList();
            foreach (var recipient in recipients)
            {
                ct.ThrowIfCancellationRequested();
                await SendAsync(channel, recipient, due, ct).ConfigureAwait(false);
            }
        }
    }

    private async ValueTask SendAsync(IChannel channel, string recipient, IReadOnlyList<AlertRecord> due, CancellationToken ct)
    {
        var key = Key(due, recipient);
        try
        {
            DeliveryAttempt attempt;
            if (channel is INotificationChannel)
            {
                var external = due.Any(a => a.SourceTrust == AlertSourceTrust.Hard);
                attempt = await registry.TrySendAsync(new NotificationRequest(key, channel.Id, recipient, Text(due), external), ct).ConfigureAwait(false);
            }
            else if (channel is IWakeChannel)
            {
                attempt = await registry.TryWakeAsync(new WakeRequest(key, channel.Id, recipient, new WakeKind(WakeKindToken)), ct).ConfigureAwait(false);
            }
            else
            {
                return;
            }

            if (attempt.Failure is { } failure && logger is not null)
            {
                AlertLog.ChannelFailed(logger, channel.Id.Value, failure.Retryable);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (logger is not null) AlertLog.ChannelFaulted(logger, ex, channel.Id.Value);
        }
    }

    /// <summary>The idempotency key: alert ids and their reminder counts, plus a hash of the recipient (the registry scopes keys per channel, not per recipient).</summary>
    private static string Key(IReadOnlyList<AlertRecord> due, string recipient)
    {
        var alerts = string.Join('-', due.Select(a => $"{a.AlertId:N}.{a.ReminderCount}"));
        var who = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(recipient)))[..16];
        return $"alert-reminder:{(alerts.Length > 120 ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(alerts))) : alerts)}:{who}";
    }

    private static string Text(IReadOnlyList<AlertRecord> due)
    {
        if (due.Count == 1)
        {
            var a = due[0];
            return $"alert {a.AlertId:N} tier={a.TierKey} kind={a.Kind}";
        }

        var counts = string.Join(',', due.GroupBy(a => a.TierKey, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}={g.Count()}"));
        var ids = string.Join(',', due.Take(_maxIdsInText).Select(a => a.AlertId.ToString("N")));
        return $"alerts open {due.Count} ({counts}) ids={ids}";
    }
}
