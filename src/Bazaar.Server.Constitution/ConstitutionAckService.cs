using Bazaar.Server.Company.Constitution.Propagation;

namespace Bazaar.Server.Company.Constitution;

/// <summary>
/// The per-Soul acknowledgement flow and activation gate (docs/design/24-company-systems-core.md, section 1: Onboarding, Propagation).
/// The commit in force comes from <see cref="IAcceptedConstitutionSource"/>, so a commit the owner has not accepted can never be
/// acknowledged and never activates a Soul. All decisions compare commits; nothing here keeps state of its own.
/// </summary>
public sealed class ConstitutionAckService(
    IAcceptedConstitutionSource accepted,
    IConstitutionAckStore store,
    TimeProvider? time = null) : IConstitutionAckService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<ConstitutionAckOutcome> AcknowledgeAsync(Guid soulId, int soulVersion, string commit, CancellationToken ct)
    {
        if (soulId == Guid.Empty || soulVersion < 1 || !ConstitutionChanged.IsValidSha(commit))
            return ConstitutionAckOutcome.Invalid;

        var current = await accepted.GetAcceptedCommitAsync(ct).ConfigureAwait(false);
        if (current is null)
            return ConstitutionAckOutcome.NoAcceptedConstitution;
        if (!string.Equals(current, commit, StringComparison.Ordinal))
            return ConstitutionAckOutcome.NotCurrentCommit;

        var recorded = await store.RecordAsync(new ConstitutionAck(soulId, soulVersion, commit, _time.GetUtcNow()), ct).ConfigureAwait(false);
        return recorded ? ConstitutionAckOutcome.Recorded : ConstitutionAckOutcome.AlreadyRecorded;
    }

    /// <inheritdoc />
    public async Task<ConstitutionGateDecision> CheckActivationAsync(Guid soulId, CancellationToken ct)
    {
        var current = await accepted.GetAcceptedCommitAsync(ct).ConfigureAwait(false);
        if (current is null)
            return new ConstitutionGateDecision(false, ConstitutionGateReason.NoAcceptedConstitution, null);

        var latest = await store.GetLatestAsync(soulId, ct).ConfigureAwait(false);
        if (latest is null)
            return new ConstitutionGateDecision(false, ConstitutionGateReason.NotAcknowledged, current);

        return string.Equals(latest.ConstitutionCommit, current, StringComparison.Ordinal)
            ? new ConstitutionGateDecision(true, ConstitutionGateReason.None, current)
            : new ConstitutionGateDecision(false, ConstitutionGateReason.AcknowledgementOutdated, current);
    }
}
