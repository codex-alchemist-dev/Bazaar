using Bazaar.Degradation;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.CodingReview.Sources;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.CodingReview.Reviewer;

/// <summary>
/// Where a review lands (doc 17, "Reviewer session and result sink" [PROPOSED]): the report goes to the card's group chat as a post by the reviewer agent,
/// and an approval sets the reviewer-approval flag on the card (doc 12, a flag only, never merge authority; there is no merge method here). A review that
/// is not an approval leaves the flag as it is: the board has no operation that clears it. Each port is resolved on use, so a missing one answers "unavailable".
/// </summary>
internal sealed partial class GcReviewResultSink(IServiceProvider services, ReviewerAgentSource reviewer, ILogger<GcReviewResultSink>? logger = null) : IReviewResultSink
{
    private const string _module = "coding-review-reviewer";
    private readonly ILogger _log = (ILogger?)logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public async Task PostReviewAsync(ReviewReport report, CancellationToken cancellationToken)
    {
        var card = await FindAsync(report.PullRequest, cancellationToken).ConfigureAwait(false);
        if (card is null)
        {
            LogNoCard(report.PullRequest.Repository, report.PullRequest.Number);
            return;
        }

        var poster = Need<IAgentPostSink>("post");
        var agent = await reviewer.ResolveAsync(cancellationToken).ConfigureAwait(false);
        var head = report.Verdict switch
        {
            ReviewVerdict.Approved => "Review: approved",
            ReviewVerdict.NotApproved => "Review: not approved",
            _ => "Review: not completed",
        };
        var family = report.SameFamily ? " (same model family as the author)" : "";
        var text = $"{head} for {report.PullRequest.Repository}#{report.PullRequest.Number} at {Short(report.PullRequest.HeadCommit)}{family}.\n\n{report.Body}";
        await poster.PostAsync(agent, Guid.NewGuid(), card.OriginGcId.ToString("D"), text, cancellationToken).ConfigureAwait(false);
        LogPosted(report.PullRequest.Repository, report.PullRequest.Number, card.OriginGcId);
    }

    public async Task SetApprovalFlagAsync(ReviewPullRequestRef pullRequest, bool approved, CancellationToken cancellationToken)
    {
        if (!approved)
        {
            return;
        }

        var card = await FindAsync(pullRequest, cancellationToken).ConfigureAwait(false);
        if (card is null)
        {
            return;
        }

        var tasks = Need<TaskService>("flag");
        var agent = await reviewer.ResolveAsync(cancellationToken).ConfigureAwait(false);
        var result = await tasks.RecordReviewApprovalAsync(card.TaskId, new TaskActor(TaskActorKind.Agent, agent), cancellationToken).ConfigureAwait(false);
        var status = result.Status.ToString();
        LogFlag(pullRequest.Repository, pullRequest.Number, status);
    }

    private async Task<ReviewCard?> FindAsync(ReviewPullRequestRef pr, CancellationToken ct) =>
        services.GetService(typeof(IReviewCardLookup)) is IReviewCardLookup lookup
            ? await lookup.FindAsync(pr.HeadCommit, pr.Number, ct).ConfigureAwait(false)
            : null;

    private T Need<T>(string part) where T : class =>
        services.GetService(typeof(T)) as T ?? throw new PartUnavailableException(new DegradedPart(_module, part, [typeof(T).Name]));

    private static string Short(string sha) => sha.Length > 12 ? sha[..12] : sha;

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Review for {Repository}#{Number} posted to chat {Gc}.")]
    private partial void LogPosted(string repository, int number, Guid gc);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Review for {Repository}#{Number} has no card, so nothing was posted.")]
    private partial void LogNoCard(string repository, int number);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Review for {Repository}#{Number} set the approval flag: {Status}.")]
    private partial void LogFlag(string repository, int number, string status);
}
