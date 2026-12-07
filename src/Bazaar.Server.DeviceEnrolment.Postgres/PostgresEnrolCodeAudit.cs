using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.DeviceEnrolment.Postgres;

/// <summary>Audits the issue of a console enrolment code (doc 32 section 5b). Ids and times only, never the code.</summary>
public sealed class PostgresEnrolCodeAudit(IAuditLog audit) : IEnrolCodeAudit
{
    public const string IssuedKind = "enrolment_code.issued";

    public Task IssuedAsync(Guid humanId, DateTimeOffset at, DateTimeOffset expiresAt, CancellationToken ct = default)
    {
        var payload = "{\"expires_at\":\"" + expiresAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture)
            + "\",\"human_id\":\"" + humanId.ToString("D") + "\"}";
        return audit.AppendAsync(new AuditEntry(at, "device-enrolment", IssuedKind, payload), ct);
    }
}
