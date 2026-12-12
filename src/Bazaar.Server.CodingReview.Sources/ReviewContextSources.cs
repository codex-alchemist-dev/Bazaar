using Bazaar.Contracts.Coding;
using Bazaar.Degradation;
using Bazaar.Server.CodingStore;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Git;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.CodingReview.Sources;

/// <summary>
/// The review's read-only inputs (doc 17, "Review context sources" [PROPOSED]): the diff from the registered clone between the PR's two
/// commits, the board card the PR serves, the card's group chat tail, and the server-owned check run for the head commit. Nothing here
/// writes. Every text it returns is wrapped as untrusted. Each port is optional and resolved on use, so a host that lacks one answers
/// "unavailable" for that read only (degrade rule, BAZAAR-COMPONENTS 4.3) instead of failing at start.
/// </summary>
internal sealed partial class ReviewContextSources(IServiceProvider services, ReviewSourcesOptions options, ILogger<ReviewContextSources>? logger = null) : IReviewContextSources
{
    private readonly ILogger _log = (ILogger?)logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    private const string _module = "coding-review-sources";

    /// <inheritdoc />
    public async Task<IReadOnlyList<DiffFile>> GetDiffAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken)
    {
        var directory = Need<IGitRepositoryDirectory>("diff");
        var git = Need<IGitProvider>("diff");
        var repos = await directory.ListAsync(cancellationToken).ConfigureAwait(false);
        var repo = repos.FirstOrDefault(r => string.Equals(r.Repo.FullName, pullRequest.Repository, StringComparison.OrdinalIgnoreCase))
            ?? throw new PartUnavailableException(new DegradedPart(_module, "diff", [$"a registered clone for {pullRequest.Repository}"]));

        var changes = await git.DiffCommitsAsync(repo.LocalClonePath, pullRequest.BaseCommit, pullRequest.HeadCommit, cancellationToken).ConfigureAwait(false);
        var files = new List<DiffFile>(Math.Min(changes.Count, options.MaxFiles));
        var bytes = 0;
        foreach (var change in changes.Take(options.MaxFiles))
        {
            // Past the byte cap a file keeps its path and kind but no hunks, so the reviewer still sees that it changed.
            var patch = bytes >= options.MaxPatchBytes ? string.Empty : change.Patch;
            bytes += patch.Length;
            files.Add(new DiffFile(
                UntrustedText.From(UntrustedTextSource.Path, change.Path),
                change.Kind switch
                {
                    DiffChangeKind.Added => ReviewChangeKind.Added,
                    DiffChangeKind.Deleted => ReviewChangeKind.Deleted,
                    _ => ReviewChangeKind.Modified,
                },
                PatchHunks.Split(patch)));
        }

        LogDiff(pullRequest.Repository, pullRequest.Number, files.Count, changes.Count);
        return files;
    }

    /// <inheritdoc />
    public async Task<TaskCardSummary?> GetTaskCardAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken)
    {
        var card = await FindCardAsync(pullRequest, cancellationToken).ConfigureAwait(false);
        LogCard(pullRequest.Repository, pullRequest.Number, card is not null);
        if (card is null)
        {
            return null;
        }

        // The card's summary is the message it was pinned from.
        var origin = (await TailAsync(card.OriginGcId, cancellationToken).ConfigureAwait(false))?.FirstOrDefault(m => m.MessageId == card.OriginMessageId);
        return new TaskCardSummary(
            UntrustedText.From(UntrustedTextSource.TaskCard, card.Title),
            UntrustedText.From(UntrustedTextSource.TaskCard, origin?.Text));
    }

    /// <inheritdoc />
    public async Task<GcThreadExcerpt?> GetGcThreadAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken)
    {
        var card = await FindCardAsync(pullRequest, cancellationToken).ConfigureAwait(false);
        if (card is null)
        {
            return null;
        }

        var tail = await TailAsync(card.OriginGcId, cancellationToken).ConfigureAwait(false);
        LogThread(pullRequest.Repository, pullRequest.Number, tail?.Count ?? 0);
        if (tail is null || tail.Count == 0)
        {
            return null;
        }

        return new GcThreadExcerpt([.. tail.Where(m => !m.Withdrawn).Select(m =>
            new GcThreadLine(m.AuthorName ?? m.AuthorId.ToString("D"), UntrustedText.From(UntrustedTextSource.GcThread, m.Text)))]);
    }

    /// <inheritdoc />
    public async Task<ReviewCheckSummary?> GetCheckSummaryAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken)
    {
        var store = Need<ICheckRunStore>("checks");
        var runs = await store.ListByCommitAsync(pullRequest.HeadCommit, cancellationToken).ConfigureAwait(false);
        LogChecks(pullRequest.Repository, pullRequest.Number, runs.Count);
        if (runs.Count == 0)
        {
            return null;
        }

        var run = runs[0];

        // The server's own verdict when the row has one; older rows fall back to build and test results. Never an agent report.
        var passed = run.Verdict is { } verdict
            ? verdict == CheckVerdict.Pass
            : run.BuildExitCode == 0 && (run.TestsFailed ?? 0) == 0;
        return new ReviewCheckSummary(
            passed,
            run.BuildExitCode,
            [.. run.Flags.Select(code => new ReviewCheckFlag(code, null, UntrustedText.From(UntrustedTextSource.CheckOutput, null)))]);
    }

    private async Task<ReviewCard?> FindCardAsync(ReviewPullRequestRef pullRequest, CancellationToken ct)
    {
        // No lookup bound means no card: the review runs without it, as the port says for a null.
        var lookup = services.GetService(typeof(IReviewCardLookup)) as IReviewCardLookup;
        return lookup is null ? null : await lookup.FindAsync(pullRequest.HeadCommit, pullRequest.Number, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<Bazaar.Contracts.Wire.WireGcMessage>?> TailAsync(Guid gcId, CancellationToken ct)
    {
        // The agent-context reader never returns a quarantined message. The card's chat is the reviewer's decision context, so it is read
        // the way an agent reads it; the grant is the card's, not a viewer's.
        return services.GetService(typeof(IGcAgentContextReader)) is IGcAgentContextReader reader
            ? await reader.ReadTailAsync(gcId, options.ThreadLines, ct).ConfigureAwait(false)
            : null;
    }

    private T Need<T>(string part) where T : class =>
        services.GetService(typeof(T)) as T ?? throw new PartUnavailableException(new DegradedPart(_module, part, [typeof(T).Name]));

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Review context for {Repository}#{Number}: {Files} of {Changed} changed files read.")]
    private partial void LogDiff(string repository, int number, int files, int changed);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Review context for {Repository}#{Number}: card found {Found}.")]
    private partial void LogCard(string repository, int number, bool found);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Review context for {Repository}#{Number}: {Lines} chat lines read.")]
    private partial void LogThread(string repository, int number, int lines);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Review context for {Repository}#{Number}: {Runs} check runs found.")]
    private partial void LogChecks(string repository, int number, int runs);
}
