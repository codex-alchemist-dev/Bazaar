using Bazaar.Server.Council.Service;
using Bazaar.Server.GcPing;

namespace Bazaar.Server.Council.GcLine;

/// <summary>
/// Posts the visible vote line through <see cref="IGcPinger"/> (docs/design/10, "Visible vote line" [PROPOSED]; doc 06, "Visible pings").
/// The voters are mentioned, so they wake for the vote as for any mention. The line is idempotent per vote and phase through the ping key.
/// </summary>
public sealed class GcVoteAnnouncer(Func<IGcPinger?> pingerSource) : ICouncilVoteAnnouncer
{
    /// <inheritdoc />
    public async Task AnnounceAsync(CouncilVoteAnnouncement announcement, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(announcement);
        if (pingerSource() is not { } pinger)
        {
            return;
        }

        // The body is sealed with a participant's key: the proposer when it is an agent, otherwise the first voter.
        if (SealAs(announcement.ProposerId, announcement.VoterIds) is not { } agent)
        {
            return;
        }

        await pinger.PostAsync(announcement.GcId, agent, CouncilVoteLine.Key(announcement.VoteId, announcement.Phase), CouncilVoteLine.Parts(announcement), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task AnnounceResultAsync(CouncilVoteResult result, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (pingerSource() is not { } pinger || SealAs(result.ProposerId, result.VoterIds) is not { } agent)
        {
            return;
        }

        await pinger.PostAsync(result.GcId, agent, CouncilVoteLine.Key(result.VoteId, result.Stage), CouncilVoteLine.Parts(result), ct).ConfigureAwait(false);
    }

    private static Guid? SealAs(string proposerId, IReadOnlyList<string> voterIds) =>
        Guid.TryParse(proposerId, out var proposer)
            ? proposer
            : voterIds.Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).FirstOrDefault(id => id is not null);
}
