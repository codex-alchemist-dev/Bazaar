using System.Globalization;
using Bazaar.Server.Alerts;

namespace Bazaar.Server.AuditAnomaly.Alerts;

/// <summary>Maps an anomaly severity to an alert tier key (doc 96 section 4). Tier keys are operator-editable, so each is a setting.</summary>
public sealed record AnomalyTierMap(string Low = "green", string Medium = "yellow", string High = "red", string Critical = "red")
{
    public string For(AnomalySeverity severity) => severity switch
    {
        AnomalySeverity.Low => Low,
        AnomalySeverity.Medium => Medium,
        AnomalySeverity.High => High,
        AnomalySeverity.Critical => Critical,
        _ => throw new ArgumentOutOfRangeException(nameof(severity)),
    };
}

/// <summary>
/// <see cref="IAnomalyAlertSink"/> over the Alerts module (doc 48 section 5.6, doc 96). One alert per fired rule, principal and
/// audience. Identifiers and counts only: no row content. When the Alerts module is off its publisher is a no-op, and the alert is
/// still in the audit chain.
/// </summary>
public sealed class AlertsAnomalySink(IAlertPublisher publisher, AnomalyTierMap tiers) : IAnomalyAlertSink
{
    public const string Producer = "audit-anomaly";

    public async Task NotifyAsync(AnomalyAlert alert, AlertAudience audience, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(alert);
        var role = audience == AlertAudience.OwnerDevices ? "owner" : "security-reviewer";
        var ids = new Dictionary<string, string>
        {
            ["rule"] = alert.RuleId,
            ["principal"] = alert.Principal,
            ["observed"] = alert.Observed.ToString(CultureInfo.InvariantCulture),
            ["threshold"] = alert.Threshold.ToString(CultureInfo.InvariantCulture),
        };
        if (alert.Session is not null)
            ids["session"] = alert.Session;
        if (alert.ContainmentId is { } containment)
            ids["containment_id"] = containment.ToString("D");

        await publisher.PublishAsync(new AlertPublication(
            Producer,
            "audit-anomaly." + alert.RuleId,
            $"{Producer}:{alert.RuleId}:{alert.Principal}:{role}",
            tiers.For(alert.Severity),
            "anomaly:" + alert.Id.ToString("D"),
            ids,
            OwningRole: role,
            SubjectOwnerId: alert.Principal), ct).ConfigureAwait(false);
    }
}
