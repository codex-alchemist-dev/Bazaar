using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.GcPing;
using Bazaar.Server.WorkLife;

namespace Bazaar.RyuseiFuda.PeerReview;

/// <summary>The production <see cref="IPeerReviewWorld"/>: boards through <see cref="TaskService"/>, the GC through <see cref="IGcPinger"/>, agents through their ports.</summary>
public sealed class PeerReviewWorld(
    TaskService tasks,
    IBoardDirectoryReader boards,
    IGcPinger pinger,
    IAgentStore agents,
    IInboxStore inbox,
    IAgentAvailabilityReader? availability) : IPeerReviewWorld
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewCard>> ReadReviewCardsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct)
    {
        var served = projectIds.Count > 0
            ? projectIds
            : [.. (await boards.ListBoardsAsync(ct).ConfigureAwait(false)).Select(b => b.BoardId)];
        var result = new List<ReviewCard>();
        foreach (var projectId in served)
        {
            var snapshot = await tasks.GetBoardSnapshotAsync(projectId, ct).ConfigureAwait(false);
            foreach (var card in snapshot.Cards.Where(c => c.State == KanbanText.ToSql(TaskState.Review)))
            {
                if (await tasks.GetTaskAsync(card.Id, ct).ConfigureAwait(false) is not { State: TaskState.Review } record)
                {
                    continue;
                }

                var links = await tasks.ListLinksAsync(record.Id, ct).ConfigureAwait(false);
                result.Add(new ReviewCard(
                    record.Id,
                    record.ProjectId,
                    record.Title,
                    record.OriginGcId,
                    record.OwnerAgentId,
                    record.Version,
                    [.. links.Where(l => l.Kind == TaskLinkKind.Pr).Select(l => l.Ref)],
                    [.. links.Where(l => l.Kind == TaskLinkKind.Commit).Select(l => l.Ref)]));
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewerCandidate>> ReviewersAsync(ReviewCard card, IReadOnlyCollection<string> roles, bool addToChat, CancellationToken ct)
    {
        var roster = await pinger.MembersAsync(card.OriginGcId, ct).ConfigureAwait(false);
        var members = roster.ActiveMembers.Where(m => m.PrincipalId != card.AssigneeId).Select(m => m.PrincipalId).ToHashSet();
        var candidates = members.AsEnumerable();
        if (addToChat)
        {
            candidates = candidates.Concat((await agents.ListActiveAgentsAsync(ct).ConfigureAwait(false)).Select(a => a.AgentId).Where(id => id != card.AssigneeId)).Distinct();
        }

        var result = new List<ReviewerCandidate>();
        foreach (var id in candidates)
        {
            if (await agents.GetListingAsync(id, ct).ConfigureAwait(false) is not { Role: { Length: > 0 } role } listing
                || !roles.Contains(role, StringComparer.OrdinalIgnoreCase)
                || await agents.GetAsync(id, ct).ConfigureAwait(false) is not { State: not AgentState.Retired and not AgentState.Created })
            {
                continue;
            }

            var canWake = availability is null || (await availability.GetAsync(id, ct).ConfigureAwait(false)).CanWake;
            var pending = await inbox.CountAsync(id, InboxState.Pending, ct).ConfigureAwait(false);
            result.Add(new ReviewerCandidate(id, listing.Name, canWake, pending, members.Contains(id)));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<bool> PostRequestAsync(ReviewCard card, ReviewerCandidate reviewer, string key, CancellationToken ct)
    {
        string? name = null, handle = null;
        if (card.AssigneeId is { } assignee)
        {
            name = (await agents.GetListingAsync(assignee, ct).ConfigureAwait(false))?.Name;
            handle = (await pinger.MembersAsync(card.OriginGcId, ct).ConfigureAwait(false)).ActiveMembers.FirstOrDefault(m => m.PrincipalId == assignee)?.Handle;
        }

        if (!reviewer.IsMember && !await pinger.JoinAsync(card.OriginGcId, reviewer.AgentId, "peer-review-join:" + card.OriginGcId.ToString("D") + ":" + reviewer.AgentId.ToString("D"), ct).ConfigureAwait(false))
        {
            return false;
        }

        var result = await pinger.PostAsync(card.OriginGcId, reviewer.AgentId, key, PeerReviewText.Request(card, reviewer, name, handle), ct).ConfigureAwait(false);
        return result.Posted;
    }

    /// <inheritdoc />
    public async Task<bool> PostFollowUpAsync(ReviewCard card, ReviewerCandidate reviewer, string key, int reminder, string? previousReviewerName, CancellationToken ct)
    {
        if (!reviewer.IsMember && !await pinger.JoinAsync(card.OriginGcId, reviewer.AgentId, "peer-review-join:" + card.OriginGcId.ToString("D") + ":" + reviewer.AgentId.ToString("D"), ct).ConfigureAwait(false))
        {
            return false;
        }

        var result = await pinger.PostAsync(card.OriginGcId, reviewer.AgentId, key, PeerReviewText.FollowUp(card, reviewer, reminder, previousReviewerName), ct).ConfigureAwait(false);
        return result.Posted;
    }
}
