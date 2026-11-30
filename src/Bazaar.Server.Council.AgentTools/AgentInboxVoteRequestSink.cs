using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Council.Service;

namespace Bazaar.Server.Council.AgentTools;

/// <summary>
/// Writes one <c>vote_request</c> inbox item per eligible voter when a vote opens or its follow-up round starts
/// (docs/design/10-council-and-voting.md, Wake; docs/design/06-agent-runtime.md, Wake model). The item has no GC line; its
/// <c>SourceRef</c> is <c>council:{voteId}:{phase}</c>, so a repeated request for the same vote and phase is a no-op.
/// A voter id that is not an agent id (a guid) is skipped. When no inbox store is available (the agents runtime is not installed) nothing is sent.
/// </summary>
public sealed class AgentInboxVoteRequestSink(Func<IInboxStore?> inboxSource) : ICouncilVoteRequestSink
{
    /// <inheritdoc />
    public async Task RequestBallotsAsync(CouncilBallotRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (inboxSource() is not { } inbox)
        {
            return;
        }

        var priority = (short)InboxPriority.Rank(InboxKind.VoteRequest);
        var sourceRef = SourceRef(request.VoteId, request.Phase);
        foreach (var voter in request.VoterIds)
        {
            if (Guid.TryParse(voter, out var agentId))
            {
                await inbox.EnqueueAsync(new InboxEnqueue(agentId, InboxKind.VoteRequest, priority, SourceRef: sourceRef), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The dedupe reference of a vote's request in one phase.</summary>
    public static string SourceRef(Guid voteId, BallotPhase phase) =>
        $"council:{voteId:D}:{(phase == BallotPhase.Independent ? "independent" : "followup")}";
}
