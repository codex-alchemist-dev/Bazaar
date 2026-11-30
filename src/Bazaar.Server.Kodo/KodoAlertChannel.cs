using Bazaar.Server.Alerts;
using Cdax.Kodo.Responder;

namespace Bazaar.Server.Kodo;

/// <summary>
/// Publishes Kodo's alert deliveries to the Alert module (docs/design/96 section 2, rows 1 and 2). Kodo stays the producer of health
/// alerts and keeps its dedupe, rate limits, breakers and escalation chain; this channel only mirrors each in-client delivery as a tier
/// alert so GCs, the client pane and the audit log see it. Info maps to green, warning to yellow and critical to red. A resolution
/// resolves the alert. Identifiers only (doc 46 15.3).
/// </summary>
public sealed class KodoAlertChannel(IAlertPublisher? alerts) : IAlertChannel
{
    /// <summary>The producer id on the alerts this channel publishes.</summary>
    public const string Producer = "kodo";

    public AlertChannelKind Kind => AlertChannelKind.InClient;

    /// <summary>Kodo's severity words as alert tiers.</summary>
    public static string TierFor(AlertSeverity severity) => severity switch
    {
        AlertSeverity.Critical => "red",
        AlertSeverity.Warning => "yellow",
        _ => "green",
    };

    /// <summary>The kind token: <c>kodo.&lt;category&gt;</c>, without doubling the prefix for categories Kodo already names <c>kodo.*</c> (state, incident).</summary>
    internal static string KindFor(IReadOnlyDictionary<string, string> ids)
    {
        var category = ids.TryGetValue("category", out var c) ? c : "health";
        return category == "kodo" || category.StartsWith("kodo.", StringComparison.Ordinal) ? category : "kodo." + category;
    }

    public async ValueTask<AlertSendOutcome> SendAsync(AlertDelivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        if (alerts is null)
        {
            return AlertSendOutcome.Sent; // the Alert module is not composed: Kodo's own routing is the whole path
        }

        var ids = delivery.Payload.Identifiers;
        var fingerprint = ids.TryGetValue("fingerprint", out var f) ? f : delivery.AlertId;
        try
        {
            if (ids.ContainsKey("resolved"))
            {
                await alerts.ResolveAsync(fingerprint, Producer, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await alerts.PublishAsync(
                    new AlertPublication(
                        Producer,
                        KindFor(ids),
                        fingerprint,
                        TierFor(delivery.Severity),
                        $"kodo-alert:{delivery.AlertId}",
                        ids.Where(p => p.Key is "alert_id" or "category" or "rule" or "severity").ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal)),
                    cancellationToken).ConfigureAwait(false);
            }

            return AlertSendOutcome.Sent;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex; // Kodo's channel breaker counts the failure
            return AlertSendOutcome.Failed;
        }
    }
}
