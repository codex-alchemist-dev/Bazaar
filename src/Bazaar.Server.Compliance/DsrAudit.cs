using System.Globalization;
using System.Text.Json.Nodes;
using Bazaar.Server.PrivacyAudit;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.Compliance;

/// <summary>Audit kinds of the data-subject request engine (doc 48 section 12).</summary>
public static class DsrAuditKinds
{
    /// <summary>A request was received.</summary>
    public const string Received = "compliance.dsr.received";

    /// <summary>A request started running.</summary>
    public const string InProgress = "compliance.dsr.in_progress";

    /// <summary>A deletion was held (legal hold) or only partly done and stays queued.</summary>
    public const string Queued = "compliance.dsr.queued";

    /// <summary>A request was completed.</summary>
    public const string Completed = "compliance.dsr.completed";

    /// <summary>A request was refused and did not run.</summary>
    public const string Refused = "compliance.dsr.refused";
}

/// <summary>
/// Writes one audit entry per state change through <see cref="IAuditLog"/>, with ids, codes and counts only: no field value, no name and no
/// text a person wrote. The payload goes through <see cref="AuditPayloadGuard"/>. This adds no hash chain of its own.
/// </summary>
internal static class DsrAudit
{
    public static Task AppendAsync(IAuditLog log, TimeProvider time, string actor, string kind, DataSubjectRequest r, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["request_id"] = r.Id.ToString("D"),
            ["person_id"] = r.PersonId.ToString("D"),
            ["request_kind"] = r.Kind.ToString(),
            ["status"] = r.Status.ToString(),
            ["due_at"] = r.DueAt.ToString("O", CultureInfo.InvariantCulture),
        };
        if (r.Outcome is not null)
            payload["outcome"] = r.Outcome;
        if (r.Erasure is { } e)
        {
            payload["erasure_outcome"] = e.KeyOutcome;
            payload["participants_removed"] = e.ParticipantsRemoved;
            payload["participants_failed"] = e.ParticipantsFailed;
            payload["tombstones_appended"] = e.TombstonesAppended;
            payload["erasure_complete"] = e.Complete;
        }

        AuditPayloadGuard.Ensure(payload);
        return log.AppendAsync(new AuditEntry(time.GetUtcNow(), actor, kind, payload.ToJsonString()), ct);
    }
}
