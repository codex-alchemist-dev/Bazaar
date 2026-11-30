using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.Watchdog;

/// <summary>
/// Writes every watchdog event to the audit log (doc 75 section 5.12): kind <c>watchdog.service.&lt;event kind&gt;</c>, actor the
/// event's <see cref="Cdax.Core.Principal"/> in <c>kind:id</c> text. Payloads carry ids, versions and counts only, never secrets or
/// content. Kicks are never audited; only these transitions are.
/// </summary>
public sealed class AuditWatchdogEventSink(IAuditLog audit) : IWatchdogEventSink
{
    /// <summary>The audit kind of an event kind.</summary>
    public static string AuditKind(string eventKind) => "watchdog.service." + eventKind;

    /// <inheritdoc />
    public async ValueTask PublishAsync(WatchdogEvent evt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(evt);
        await audit.AppendAsync(new AuditEntry(evt.At, evt.Actor.ToString(), AuditKind(evt.Kind), Payload(evt)), ct).ConfigureAwait(false);
    }

    internal static string Payload(WatchdogEvent evt)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("service", evt.ServiceId);
            if (evt.InstanceId is not null)
            {
                json.WriteString("instance", evt.InstanceId);
            }

            if (evt.Version is not null)
            {
                json.WriteString("version", evt.Version);
            }

            if (evt.SilentForSeconds is { } silent)
            {
                json.WriteNumber("silent_for_s", Math.Round(silent));
            }

            if (evt.Reason is not null)
            {
                json.WriteString("reason", evt.Reason);
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
