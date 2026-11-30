namespace Bazaar.Server.Company.Constitution;

/// <summary>
/// One Soul's acknowledgement of one accepted Constitution commit (docs/design/24-company-systems-core.md, Data and interfaces:
/// <c>constitution_ack (soul_id, soul_version, constitution_commit char(40), acked_at)</c>).
/// </summary>
/// <param name="SoulId">The Soul that acknowledged.</param>
/// <param name="SoulVersion">The Soul version that acknowledged; at least 1.</param>
/// <param name="ConstitutionCommit">The accepted commit the Soul read: 40 lowercase hex characters.</param>
/// <param name="AckedAt">When the acknowledgement was recorded.</param>
public sealed record ConstitutionAck(Guid SoulId, int SoulVersion, string ConstitutionCommit, DateTimeOffset AckedAt);

/// <summary>Supplies the Constitution commit that is accepted now. The owner's acceptance of a commit is the source (doc 24: no activation without an accepted commit).</summary>
public interface IAcceptedConstitutionSource
{
    /// <summary>The commit in force, or null when the owner has accepted none yet.</summary>
    Task<string?> GetAcceptedCommitAsync(CancellationToken ct);
}

/// <summary>Storage of acknowledgements. The Postgres form sits over <c>constitution_ack</c>.</summary>
public interface IConstitutionAckStore
{
    /// <summary>Stores an acknowledgement. A repeat of the same Soul, version and commit changes nothing; returns false then.</summary>
    Task<bool> RecordAsync(ConstitutionAck ack, CancellationToken ct);

    /// <summary>The Soul's most recent acknowledgement, or null when it never acknowledged.</summary>
    Task<ConstitutionAck?> GetLatestAsync(Guid soulId, CancellationToken ct);
}

/// <summary>Result of <see cref="IConstitutionAckService.AcknowledgeAsync"/>.</summary>
public enum ConstitutionAckOutcome
{
    /// <summary>The acknowledgement was recorded.</summary>
    Recorded,

    /// <summary>The Soul had already acknowledged this commit at this version; nothing changed.</summary>
    AlreadyRecorded,

    /// <summary>The owner has accepted no commit, so there is nothing to acknowledge.</summary>
    NoAcceptedConstitution,

    /// <summary>The commit named is not the commit in force. A Soul acknowledges the current commit only.</summary>
    NotCurrentCommit,

    /// <summary>The commit is not 40 lowercase hex characters, the Soul id is empty or the version is below 1.</summary>
    Invalid,
}

/// <summary>Why a Soul may not be active.</summary>
public enum ConstitutionGateReason
{
    /// <summary>Not denied: the Soul acknowledged the commit in force.</summary>
    None,

    /// <summary>The owner has accepted no Constitution commit, so no Soul can be active (doc 24).</summary>
    NoAcceptedConstitution,

    /// <summary>The Soul never acknowledged any commit.</summary>
    NotAcknowledged,

    /// <summary>The Soul acknowledged an older commit; the Constitution changed since and the Soul must acknowledge again (doc 24, Propagation).</summary>
    AcknowledgementOutdated,
}

/// <summary>The answer of <see cref="IConstitutionAckService.CheckActivationAsync"/>.</summary>
/// <param name="Allowed">True when the Soul acknowledged the commit in force.</param>
/// <param name="Reason">Why not; <see cref="ConstitutionGateReason.None"/> when allowed.</param>
/// <param name="RequiredCommit">The commit the Soul has to acknowledge, or null when none is accepted.</param>
public readonly record struct ConstitutionGateDecision(bool Allowed, ConstitutionGateReason Reason, string? RequiredCommit);

/// <summary>
/// Per-Soul Constitution acknowledgement and the activation gate (docs/design/24, section 1: Onboarding and Propagation, PROPOSED).
/// A Soul is active only while its latest acknowledgement names the commit in force, so an accepted change re-requires every Soul's
/// acknowledgement without any state change of its own.
/// </summary>
public interface IConstitutionAckService
{
    /// <summary>Records that a Soul read and acknowledged <paramref name="commit"/>, which must be the commit in force.</summary>
    Task<ConstitutionAckOutcome> AcknowledgeAsync(Guid soulId, int soulVersion, string commit, CancellationToken ct);

    /// <summary>Whether the Soul may be active now. Fails closed: with no accepted commit or no acknowledgement the answer is no.</summary>
    Task<ConstitutionGateDecision> CheckActivationAsync(Guid soulId, CancellationToken ct);
}
