using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.SleepWake;

/// <summary>
/// Writes every sleep/wake event to the audit log (doc 75 section 5.12) as <c>sleepwake.&lt;kind&gt;</c> with the event's
/// <see cref="Cdax.Core.Principal"/> as the actor in <c>kind:id</c> text. Payloads carry ids, triggers and counts only.
/// </summary>
public sealed class AuditSleepWakeEventSink(IAuditLog audit) : ISleepWakeEventSink
{
    /// <summary>The audit kind of an event kind (<c>policy_changed</c> is <c>sleepwake.policy.changed</c>, <c>action_denied</c> is <c>sleepwake.action.denied</c>).</summary>
    public static string AuditKind(string eventKind) => eventKind switch
    {
        SleepWakeEventKinds.PolicyChanged => "sleepwake.policy.changed",
        SleepWakeEventKinds.ActionDenied => "sleepwake.action.denied",
        _ => "sleepwake." + eventKind,
    };

    /// <inheritdoc />
    public async ValueTask PublishAsync(SleepWakeEvent evt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(evt);
        await audit.AppendAsync(new AuditEntry(evt.At, evt.Actor.ToString(), AuditKind(evt.Kind), Payload(evt)), ct).ConfigureAwait(false);
    }

    internal static string Payload(SleepWakeEvent evt)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("service", evt.ServiceId);
            json.WriteString("trigger", evt.Trigger);
            if (evt.Version is not null)
            {
                json.WriteString("version", evt.Version);
            }

            if (evt.Reason is not null)
            {
                json.WriteString("reason", evt.Reason);
            }

            if (evt.DurationMs is { } ms)
            {
                json.WriteNumber("duration_ms", ms);
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
