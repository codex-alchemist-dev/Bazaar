using Bazaar.Server.Modules.Releases;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Rollout;

/// <summary>
/// Update-offer filtering by ring and halted state (doc 49 sections 6 and 7). A halted build is never offered. A rolling build is offered
/// only to installs inside its current ring: the owner's canary list, the early opt-in list, or the ring Kodo's assigner gives the install
/// for this release (read through <see cref="IRingMembership"/>). A complete build goes to every install on the channel. A store failure refuses the offer.
/// </summary>
public sealed class RolloutOfferFilter : IRolloutOfferFilter
{
    private readonly IRingMembership _membership;
    private readonly IRolloutStore _store;
    private readonly RolloutOptions _options;
    private readonly ILogger<RolloutOfferFilter> _log;

    /// <summary>Creates the filter.</summary>
    public RolloutOfferFilter(IRolloutStore store, IRingMembership membership, RolloutOptions options, ILogger<RolloutOfferFilter> log)
    {
        ArgumentNullException.ThrowIfNull(membership);
        _membership = membership;
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(log);
        _store = store;
        _options = options;
        _log = log;
    }

    /// <inheritdoc />
    public async ValueTask<OfferDecision> DecideAsync(string installId, string channel, string version, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(installId) || RolloutIds.ReleaseId(channel, version) is not { } releaseId || !RolloutMapping.TryChannel(channel, out ReleaseChannel installChannel))
        {
            return new OfferDecision(false, OfferReasons.NotInRing);
        }

        RolloutRecord? record;
        try
        {
            record = await _store.GetAsync(releaseId, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            RolloutLog.OfferStoreUnavailable(_log, ex, releaseId);
            return new OfferDecision(false, OfferReasons.StoreUnavailable);
        }

        if (record is null)
        {
            return _options.RequireRecord ? new OfferDecision(false, OfferReasons.RecordRequired) : new OfferDecision(true, OfferReasons.Unmanaged);
        }

        if (RolloutMapping.ToCandidate(record) is not { } candidate)
        {
            return new OfferDecision(false, OfferReasons.NotRolling);
        }

        switch (candidate.Status)
        {
            case ReleaseCandidateStatus.Halted:
                return new OfferDecision(false, OfferReasons.Halted);
            case ReleaseCandidateStatus.Candidate:
                return new OfferDecision(false, OfferReasons.NotRolling);
            case ReleaseCandidateStatus.Complete:
                return ReleaseEligibility.IsEligible(installChannel, candidate.Channel)
                    ? new OfferDecision(true, OfferReasons.Complete)
                    : new OfferDecision(false, OfferReasons.NotInRing);
        }

        // Nested rings: an install whose ring for this release is canary sees the build from canary on, early from early on, broad at broad.
        bool listed = _options.CanaryInstalls.Contains(installId) || (candidate.Ring >= ReleaseRing.Early && _options.EarlyInstalls.Contains(installId));
        bool inRing = RolloutMapping.TryRing(_membership.RingFor(releaseId, installId), out ReleaseRing installRing) && installRing <= candidate.Ring;
        return ReleaseEligibility.IsOffered(listed || inRing, installChannel, candidate)
            ? new OfferDecision(true, OfferReasons.InRing)
            : new OfferDecision(false, OfferReasons.NotInRing);
    }
}
