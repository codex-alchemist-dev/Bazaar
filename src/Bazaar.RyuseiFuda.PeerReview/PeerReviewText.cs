using System.Globalization;
using Bazaar.Server.TeamChat;

namespace Bazaar.RyuseiFuda.PeerReview;

/// <summary>The words of a review request (docs/design/12, "Peer review of cards in Review"). Plain text, ids and titles only.</summary>
public static class PeerReviewText
{
    /// <summary>Builds the message: mention, card, links, and what to do next. The assignee's name and handle are plain text.</summary>
    public static IReadOnlyList<PingPart> Request(ReviewCard card, ReviewerCandidate reviewer, string? assigneeName, string? assigneeHandle)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(reviewer);
        var assignee = assigneeName is null
            ? "the card has no agent assignee"
            : assigneeHandle is null ? $"assignee {assigneeName}" : $"assignee {assigneeName} (handle {assigneeHandle})";
        var links = card.PrLinks.Count + card.CommitLinks.Count == 0
            ? "No PR or commit is linked."
            : "Attached: " + string.Join(", ", card.PrLinks.Select(p => $"PR {p}").Concat(card.CommitLinks.Select(c => $"commit {Short(c)}"))) + ".";
        var next = card.PrLinks.Count > 0
            ? "Read the change (the review tool takes the pull request and its two commits), reply here with your review, and say plainly whether you approve. The merge moves this card to Done, so do not move it yourself; if it needs changes, move it back to in_progress with kanban.transition and a reason that lists them, and mention the assignee so they pick it up."
            : "Read the change, reply here with your review, then move the card with kanban.transition: to done if it is good, or back to in_progress with a reason that lists what to change. If you send it back, mention the assignee so they pick it up.";
        return
        [
            PingPart.Mention(reviewer.AgentId, reviewer.Name),
            PingPart.Text(string.Create(
                CultureInfo.InvariantCulture,
                $", review requested for card \"{card.Title}\" (card {card.TaskId:D}, version {card.Version}), {assignee}. {links} {next}")),
        ];
    }

    private static string Short(string sha) => sha.Length > 12 ? sha[..12] : sha;
}
