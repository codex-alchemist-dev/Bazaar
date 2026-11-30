namespace Bazaar.Server.DeviceEnrolment.Postgres;

/// <summary>
/// The kind and the canonical payload of the audit row one committed enrolment writes (doc 32 section 5b). The row itself is appended by
/// <c>ITransactionalAuditLog.AppendInTransactionAsync</c> on the enrolment's own transaction, so the hash chain, the append lock and the
/// head read all belong to the audit log, not to this module. The payload carries ids only, never key material.
/// </summary>
internal static class EnrolmentAuditRow
{
    /// <summary>The kind <c>PrivacyAuditKinds.ApprovalKeyEnrolled</c> names.</summary>
    public const string Kind = "approval_key.enrolled";

    /// <summary>Keys sorted ordinally, no whitespace: the canonical form the privacy audit recorder writes.</summary>
    public static string Payload(Guid enrolmentId, Guid deviceId) =>
        "{\"device_id\":\"" + deviceId.ToString("D") + "\",\"enrolment_id\":\"" + enrolmentId.ToString("D") + "\"}";
}
