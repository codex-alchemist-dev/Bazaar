using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.TeamChat;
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
    public async Task<IReadOnlyList<ReviewerCandidate>> ReviewersAsync(ReviewCard card, IReadOnlyCollection<string> roles, CancellationToken ct)
    {
        var roster = await pinger.MembersAsync(card.OriginGcId, ct).ConfigureAwait(false);
        var result = new List<ReviewerCandidate>();
        foreach (var member in roster.ActiveMembers.Where(m => m.PrincipalId != card.AssigneeId).DistinctBy(m => m.PrincipalId))
        {
            if (await agents.GetListingAsync(member.PrincipalId, ct).ConfigureAwait(false) is not { Role: { Length: > 0 } role } listing
                || !roles.Contains(role, StringComparer.OrdinalIgnoreCase)
                || await agents.GetAsync(member.PrincipalId, ct).ConfigureAwait(false) is not { State: not AgentState.Retired and not AgentState.Created })
            {
                continue;
            }

            var canWake = availability is null || (await availability.GetAsync(member.PrincipalId, ct).ConfigureAwait(false)).CanWake;
            var pending = await inbox.CountAsync(member.PrincipalId, InboxState.Pending, ct).ConfigureAwait(false);
            result.Add(new ReviewerCandidate(member.PrincipalId, listing.Name, canWake, pending));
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

        var result = await pinger.PostAsync(card.OriginGcId, reviewer.AgentId, key, PeerReviewText.Request(card, reviewer, name, handle), ct).ConfigureAwait(false);
        return result.Posted;
    }
}
