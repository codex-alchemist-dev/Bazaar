namespace Bazaar.Server.OwnerRecovery;

/// <summary>
/// Hands one sealed share envelope to its backup owner (doc 48 section 7a, PROPOSED). The server keeps no copy after the call returns.
/// Delivery is out of band (a file the backup owner downloads once, a hand-over at the console); no default implementation exists.
/// </summary>
public interface IShareDeliverySink
{
    /// <summary>Delivers <paramref name="envelope"/> to <paramref name="backupOwnerId"/>.</summary>
    Task DeliverAsync(string backupOwnerId, ReadOnlyMemory<byte> envelope, CancellationToken ct = default);
}

/// <summary>
/// Revokes every approval key and credential of the owner's existing devices when a recovery completes (doc 48 section 7: "the old keys
/// are revoked"). Fail closed: with no implementation registered, enrolling a new owner device after recovery is refused.
/// </summary>
public interface IOwnerDeviceRevoker
{
    /// <summary>Revokes all live devices of the owner human. Returns how many were revoked.</summary>
    Task<int> RevokeAllAsync(Guid ownerHumanId, string reason, CancellationToken ct = default);
}

/// <summary>Why <c>EnrolNewOwnerDeviceAsync</c> did or did not issue a code.</summary>
public enum RecoveryEnrolmentStatus
{
    /// <summary>Old keys revoked and a one-time enrolment code issued.</summary>
    Issued,

    /// <summary>The recovery case is not in the Completed state.</summary>
    CaseNotCompleted,

    /// <summary>No revoker is registered, so the old keys cannot be revoked.</summary>
    RevokerMissing,

    /// <summary>The revoker threw; nothing was issued.</summary>
    RevokeFailed,
}

/// <summary>Outcome of enrolment after a completed recovery. <paramref name="Code"/> is set only when issued and shown once.</summary>
public sealed record RecoveryEnrolmentResult(RecoveryEnrolmentStatus Status, string? Code = null, int RevokedDevices = 0);
