using Bazaar.Server.Components.Backup.Recovery;

namespace Bazaar.Server.OwnerRecovery;

/// <summary>A stored case with the revision used for optimistic updates.</summary>
public sealed record StoredRecoveryCase(RecoveryCase Case, long Revision);

/// <summary>
/// Durable owner-recovery cases (doc 48 section 7a). At most one case is open (not Completed or Cancelled) at a time. The
/// events a transition produced are written in the same transaction as the case, so a case never moves without its audit rows.
/// There is no in-memory production implementation: with no store registered the HTTP routes answer 503 (fail closed).
/// </summary>
public interface IRecoveryCaseStore
{
    /// <summary>The case, or null.</summary>
    Task<StoredRecoveryCase?> GetAsync(string caseId, CancellationToken ct = default);

    /// <summary>The single open case, or null.</summary>
    Task<StoredRecoveryCase?> GetOpenAsync(CancellationToken ct = default);

    /// <summary>
    /// Inserts a new case with its events and a fresh nonce (16 or more random bytes). Returns false when another case is open or the
    /// id exists.
    /// </summary>
    Task<bool> TryInsertAsync(RecoveryCase created, IReadOnlyList<RecoveryAuditEvent> events, byte[] nonce, CancellationToken ct = default);

    /// <summary>
    /// Writes the updated state of a case and its events if the stored revision is still <paramref name="expectedRevision"/>. Returns false on
    /// a lost race, in which case the caller re-reads and retries.
    /// </summary>
    Task<bool> TryUpdateAsync(RecoveryCase updated, long expectedRevision, IReadOnlyList<RecoveryAuditEvent> events, CancellationToken ct = default);

    /// <summary>The per-case nonce the hardware-key challenge is built from, or null.</summary>
    Task<byte[]?> GetNonceAsync(string caseId, CancellationToken ct = default);
}

/// <summary>Registered backup owners and their FIDO2 hardware keys (doc 48 section 7; user verification required).</summary>
public interface IRecoveryMemberStore
{
    /// <summary>The ids of every registered backup owner, in ordinal order.</summary>
    Task<IReadOnlyList<string>> ListMemberIdsAsync(CancellationToken ct = default);

    /// <summary>The credentials of one backup owner. Empty when the member is unknown.</summary>
    Task<IReadOnlyList<Fido2Credential>> CredentialsAsync(string memberId, CancellationToken ct = default);

    /// <summary>Registers a backup owner credential. Idempotent on the credential id.</summary>
    Task AddCredentialAsync(string memberId, Fido2Credential credential, CancellationToken ct = default);

    /// <summary>Stores the counter after an accepted assertion. Returns false if the stored count is not lower than <paramref name="newSignCount"/>.</summary>
    Task<bool> AdvanceSignCountAsync(string memberId, byte[] credentialId, uint newSignCount, CancellationToken ct = default);

    /// <summary>Replaces the whole backup-owner set and the policy values atomically (setup).</summary>
    Task SaveQuorumAsync(QuorumPolicy policy, IReadOnlyList<string> memberIds, CancellationToken ct = default);

    /// <summary>The saved policy, or null when none was set up.</summary>
    Task<QuorumPolicy?> GetQuorumAsync(CancellationToken ct = default);
}
