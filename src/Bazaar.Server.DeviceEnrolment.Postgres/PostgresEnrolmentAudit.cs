using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.DeviceEnrolment.Postgres;

/// <summary>
/// Writes a refused enrolment to the audit log (doc 32 section 5b: every step of the ceremony, success or refusal, is audited with the
/// reason code and never key material). Success is audited inside the store's commit transaction.
/// </summary>
public sealed class PostgresEnrolmentAudit(IAuditLog audit) : IEnrolmentAudit
{
    /// <summary>The audit kind of a refused enrolment.</summary>
    public const string RefusedKind = "approval_key.enrol_refused";

    /// <inheritdoc />
    public Task RefusedAsync(Guid humanId, Guid deviceId, EnrolmentVerdict verdict, DateTimeOffset at, CancellationToken ct = default)
    {
        var payload = "{\"device_id\":\"" + deviceId.ToString("D") + "\",\"human_id\":\"" + humanId.ToString("D") + "\",\"verdict\":\"" + verdict + "\"}";
        return audit.AppendAsync(new AuditEntry(at, "device-enrolment", RefusedKind, payload), ct);
    }
}
