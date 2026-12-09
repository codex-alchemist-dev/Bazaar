namespace Bazaar.Server.Modules.Releases;

/// <summary>
/// Which candidates an install may be offered. Pure: the caller supplies the install's channel and ring answer.
/// </summary>
public static class ReleaseEligibility
{
    /// <summary>
    /// Exact match. A candidate reaches only installs on its own channel, so a Beta install never gets a Stable-only
    /// candidate and a Stable install never gets a Beta candidate. Moving an install to another channel is a separate
    /// audited decision (doc 49 section 6), not something a candidate does.
    /// </summary>
    public static bool IsEligible(ReleaseChannel installChannel, ReleaseChannel candidateChannel) =>
        installChannel == candidateChannel;

    /// <summary>
    /// True when this install should be offered the candidate now: the candidate is rolling (a halted or not yet started candidate is never
    /// offered), the channel matches, and the install is inside the candidate's current ring. Ring membership has one rule, Kodo's ring assigner
    /// (doc 46 section 16.11, owner decision 2026-12-09); the caller reads it through its port and passes the answer in.
    /// </summary>
    /// <param name="installInRing">True when the install's ring for this release is at or before the candidate's current ring, or the owner listed it.</param>
    public static bool IsOffered(bool installInRing, ReleaseChannel installChannel, ReleaseCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        return candidate.Status == ReleaseCandidateStatus.Rolling
            && IsEligible(installChannel, candidate.Channel)
            && installInRing;
    }
}
