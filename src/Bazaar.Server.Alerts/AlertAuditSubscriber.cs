using System.Text.Json;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.Alerts;

/// <summary>
/// Copies every alert event into the Tabula audit log (docs/design/96 section 10). The alert's own <c>alert_event</c> rows stay the
/// module's record; this is the tamper-evident copy. Payloads hold identifiers only. Absent Tabula, this subscriber is not registered.
/// </summary>
public sealed class AlertAuditSubscriber(IAuditLog audit) : IAlertSubscriber
{
    public const string KindPrefix = "alert.";

    public ValueTask OnAlertChangedAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("alert_id", alert.AlertId);
            w.WriteString("producer", alert.Producer);
            w.WriteString("kind", alert.Kind);
            w.WriteString("tier", alert.TierKey);
            w.WriteString("state", alert.State.ToString());
            if (change.Detail is not null)
            {
                w.WriteString("detail", change.Detail);
            }

            w.WriteEndObject();
        }

        var payload = System.Text.Encoding.UTF8.GetString(buffer.ToArray());
        var actor = change.ActorKind == AlertActorKind.System ? change.ActorId : $"{change.ActorKind.ToString().ToLowerInvariant()}:{change.ActorId}";
        return new ValueTask(audit.AppendAsync(new AuditEntry(change.At, actor, KindPrefix + change.Kind, payload), ct));
    }
}
