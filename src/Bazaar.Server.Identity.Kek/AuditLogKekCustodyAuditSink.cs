using System.Text.Json;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// Writes KEK custody events (doc 48 section 5) to the host audit log. Each entry carries the keyring kind and the detail text, which by
/// contract never contains key material. A failed append fails the open, as <see cref="IKekCustodyAuditSink"/> requires.
/// </summary>
public sealed class AuditLogKekCustodyAuditSink(IAuditLog log, string actor = "kek") : IKekCustodyAuditSink
{
    public async ValueTask RecordAsync(KekCustodyAuditEvent auditEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        ArgumentException.ThrowIfNullOrWhiteSpace(auditEvent.Kind);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("keyring", auditEvent.KeyringKind);
            writer.WriteString("detail", auditEvent.Detail);
            writer.WriteEndObject();
        }

        var payload = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        await log.AppendAsync(new AuditEntry(auditEvent.At, actor, auditEvent.Kind, payload), cancellationToken).ConfigureAwait(false);
    }
}
