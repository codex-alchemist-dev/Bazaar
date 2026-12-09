namespace Bazaar.Erasure.Abstractions;

public enum PersonKeyOutcome
{
    /// <summary>This run destroyed the person's key or keys.</summary>
    Destroyed,

    /// <summary>The keys were already destroyed by an earlier run. A repeat run lands here and is not an error.</summary>
    AlreadyDestroyed,

    /// <summary>No key row exists for the person, so there is nothing to destroy. Treated as not destroyed (incomplete).</summary>
    NoKeyOnFile,

    /// <summary>Key destruction threw. The message is in <see cref="ErasureReport.KeyError"/>.</summary>
    Failed,

    /// <summary>
    /// An active legal hold covers the person. No key was destroyed and no participant ran. The erasure is queued, not refused,
    /// and is not complete.
    /// </summary>
    HeldQueued,
}

/// <summary>One participant's name and what it reported.</summary>
public sealed record ParticipantOutcome(string Name, ErasureParticipantResult Result);

/// <summary>
/// The outcome of one erasure run for one person. <see cref="IsComplete"/> is false whenever the key was not destroyed or any
/// participant failed; a failure never hides the key result, because both are recorded.
/// </summary>
public sealed record ErasureReport(
    Guid PersonId,
    PersonKeyOutcome KeyOutcome,
    string? KeyError,
    IReadOnlyList<ParticipantOutcome> Participants)
{
    /// <summary>
    /// What the tombstone step did, or null when it did not run (key not destroyed, or no tombstone writer registered). Set by the
    /// coordinator.
    /// </summary>
    public ErasureTombstoneResult? Tombstones { get; init; }

    /// <summary>The tombstone step threw; the exception type is here and the erasure is incomplete. Set by the coordinator.</summary>
    public string? TombstoneError { get; init; }

    /// <summary>
    /// True when this run appended a signed erasure proof (<c>erasure.proof</c>) to the audit chain in the key destruction's
    /// transaction. Set by the coordinator. A run with no proof is still a valid erasure; see <see cref="ProofNotIssuedReason"/>.
    /// </summary>
    public bool ProofIssued { get; init; }

    /// <summary>
    /// Why no proof was issued: a fixed reason code (no signer, no salt, no backup expiry, no transactional audit log, provider
    /// without a shared transaction, key not destroyed by this run). Null when <see cref="ProofIssued"/> is true. Never affects
    /// <see cref="IsComplete"/>.
    /// </summary>
    public string? ProofNotIssuedReason { get; init; }

    /// <summary>True when the person's key is destroyed now or was destroyed by an earlier run.</summary>
    public bool KeyDestroyed => KeyOutcome is PersonKeyOutcome.Destroyed or PersonKeyOutcome.AlreadyDestroyed;

    /// <summary>True only when the key is destroyed and no participant failed. Mechanical result; not a legal finding.</summary>
    public bool IsComplete =>
        KeyDestroyed && TombstoneError is null && Participants.All(p => p.Result.Status != ErasureParticipantStatus.Failed);

    /// <summary>Human-readable reasons the erasure is incomplete. Empty when <see cref="IsComplete"/> is true.</summary>
    public IReadOnlyList<string> Failures
    {
        get
        {
            var reasons = new List<string>();
            switch (KeyOutcome)
            {
                case PersonKeyOutcome.Failed:
                    reasons.Add($"key destruction failed: {KeyError}");
                    break;
                case PersonKeyOutcome.NoKeyOnFile:
                    reasons.Add("no key on file for this person");
                    break;
                case PersonKeyOutcome.HeldQueued:
                    reasons.Add("legal hold active; erasure queued");
                    break;
            }

            if (TombstoneError is not null)
                reasons.Add($"tombstone failed: {TombstoneError}");

            foreach (var p in Participants.Where(p => p.Result.Status == ErasureParticipantStatus.Failed))
                reasons.Add($"participant '{p.Name}' failed: {p.Result.Error}");

            return reasons;
        }
    }
}
