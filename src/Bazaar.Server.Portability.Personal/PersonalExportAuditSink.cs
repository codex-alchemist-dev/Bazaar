using System.Text.Json.Nodes;
using Bazaar.Server.PrivacyAudit;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.Portability.Personal;

/// <summary>
/// <see cref="IPersonalExportAuditSink"/> over <see cref="IAuditLog"/> (doc 15). The payload holds subject ids, a count and flags only:
/// no field name, no value, no key id. It goes through <see cref="AuditPayloadGuard"/>. A log that cannot store throws, which the
/// exporter turns into a refusal before any key is used.
/// </summary>
public sealed class PersonalExportAuditSink(IAuditLog log) : IPersonalExportAuditSink
{
    /// <inheritdoc />
    public Task AppendAsync(PersonalExportAuditRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        var subjects = new JsonArray();
        foreach (var s in record.Subjects)
            subjects.Add((JsonNode?)JsonValue.Create(s));
        var payload = new JsonObject
        {
            ["subjects"] = subjects,
            ["subject_count"] = record.Subjects.Count,
            ["plaintext"] = record.Plaintext,
        };
        if (record.Refusal is not null)
            payload["refusal"] = record.Refusal;

        AuditPayloadGuard.Ensure(payload);
        return log.AppendAsync(new AuditEntry(record.At, record.Actor, record.Kind, payload.ToJsonString()), ct);
    }
}
