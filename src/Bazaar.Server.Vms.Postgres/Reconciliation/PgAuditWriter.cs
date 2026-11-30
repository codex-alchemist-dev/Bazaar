using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.Vms.Reconciliation;

/// <summary>
/// The VM component's audit writer. It builds the <c>{"subject": ..., "detail": ...}</c> payload and hands the entry to the
/// shared <see cref="IAuditLog"/> (the one writer of <c>audit_log</c>, <c>PostgresAuditLog</c>). It holds no hashing, no append
/// lock and no SQL, so the VM component's rows join the same Cdax.Tabula chain as every other module's rows.
/// The VM component does not reference Bazaar.Server; it sees only the abstractions in Bazaar.Audit.Abstractions.
/// </summary>
/// <param name="auditLog">The registered audit log that persists and chains the entry.</param>
/// <param name="actor">The actor text recorded on each entry.</param>
public sealed class PgAuditWriter(IAuditLog auditLog, string actor = "vm-component") : IAuditWriter
{
    /// <summary>Appends one VM audit entry. The record's action becomes the entry kind; the timestamp is kept as given.</summary>
    /// <exception cref="ArgumentException">The record has no action, or its detail is not a JSON object.</exception>
    public async Task WriteAsync(AuditRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrEmpty(record.Action);
        var payload = BuildPayload(record);

        await auditLog.AppendAsync(new AuditEntry(record.At, actor, record.Action, payload), ct).ConfigureAwait(false);
    }

    /// <summary>Builds <c>{"subject": ..., "detail": ...}</c>. The log canonicalises the JSON, so the text here need not be minified.</summary>
    private static string BuildPayload(AuditRecord record)
    {
        JsonNode? detail;
        try
        {
            detail = JsonNode.Parse(record.Detail);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("Audit detail must be a JSON document.", nameof(record), ex);
        }
        if (detail is null)
            throw new ArgumentException("Audit detail must be a JSON document.", nameof(record));

        return new JsonObject
        {
            ["subject"] = record.Subject.ToString(),
            ["detail"] = detail,
        }.ToJsonString();
    }
}
