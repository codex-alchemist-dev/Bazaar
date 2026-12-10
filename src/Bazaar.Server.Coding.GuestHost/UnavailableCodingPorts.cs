using Bazaar.Degradation;
using Bazaar.Server.CodingReview;
using Bazaar.Server.RepoMap;

namespace Bazaar.Server.Coding.GuestHost;

/// <summary>
/// The single-worktree repo workspace, which has no worktree key and so cannot be bound. It only keeps the single-worktree search and repo map
/// services resolvable; the tools themselves read through <see cref="IRepoWorkspaceSource"/> (doc 17, worktree-keyed repo workspace), which
/// wins when bound. A direct use answers a tool error (docs/design/BAZAAR-COMPONENTS.md section 4.3, degrade rule).
/// </summary>
internal sealed class UnavailableRepoWorkspace(DegradedPart part) : IRepoWorkspace
{
    /// <inheritdoc />
    public Task<WorkspaceOutput> RunAsync(IReadOnlyList<string> argv, TimeSpan timeout, int maxOutputBytes, CancellationToken ct) =>
        throw new RepoToolException("The repo workspace is " + part.Reason + ".");

    /// <inheritdoc />
    public Task<byte[]?> ReadFileAsync(string relativePath, int maxBytes, CancellationToken ct) =>
        throw new RepoToolException("The repo workspace is " + part.Reason + ".");
}

/// <summary>The review context sources until the pull request, task card, chat and check sources are bound: every read says the part is unavailable.</summary>
internal sealed class UnavailableReviewContextSources(DegradedPart part) : IReviewContextSources
{
    /// <inheritdoc />
    public Task<IReadOnlyList<DiffFile>> GetDiffAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken) => throw new PartUnavailableException(part);

    /// <inheritdoc />
    public Task<TaskCardSummary?> GetTaskCardAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken) => throw new PartUnavailableException(part);

    /// <inheritdoc />
    public Task<GcThreadExcerpt?> GetGcThreadAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken) => throw new PartUnavailableException(part);

    /// <inheritdoc />
    public Task<ReviewCheckSummary?> GetCheckSummaryAsync(ReviewPullRequestRef pullRequest, CancellationToken cancellationToken) => throw new PartUnavailableException(part);
}

/// <summary>The reviewer model directory until a source of reviewer pools is bound: no pool is known, so a review finds no reviewer and does not run.</summary>
internal sealed class UnavailableReviewModelDirectory : IReviewModelDirectory
{
    /// <inheritdoc />
    public Task<ReviewerPool?> GetPoolAsync(string authorModelId, CancellationToken cancellationToken) => Task.FromResult<ReviewerPool?>(null);
}

/// <summary>The reviewer session until the agent runtime can run a read-only reviewer: a review that reaches it is not approved (fail closed).</summary>
internal sealed class UnavailableReviewerSession(DegradedPart part) : IReviewerSession
{
    /// <inheritdoc />
    public Task<ReviewerSessionResult> RunAsync(ReviewerSessionRequest request, CancellationToken cancellationToken) => throw new PartUnavailableException(part);
}

/// <summary>The review result sink until review reports and the approval flag have a destination: nothing is posted and no flag is set.</summary>
internal sealed class UnavailableReviewResultSink(DegradedPart part) : IReviewResultSink
{
    /// <inheritdoc />
    public Task PostReviewAsync(ReviewReport report, CancellationToken cancellationToken) => throw new PartUnavailableException(part);

    /// <inheritdoc />
    public Task SetApprovalFlagAsync(ReviewPullRequestRef pullRequest, bool approved, CancellationToken cancellationToken) => throw new PartUnavailableException(part);
}

/// <summary>
/// Registers the stand-ins for the harness ports nothing binds yet (the repo workspace has no worktree key; the review sources need the PR,
/// board and GC readers). The harness assembles and the tools that read them answer "unavailable"; a module that binds them first wins (TryAdd).
/// </summary>
internal static class UnavailableCodingPorts
{
    internal static void TryAddAll(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
    {
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IRepoWorkspace>(services, new UnavailableRepoWorkspace(new DegradedPart("coding-runner", "repo-workspace", ["a worktree-aware IRepoWorkspace"])));
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IReviewModelDirectory, UnavailableReviewModelDirectory>(services);
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IReviewerSession>(services, new UnavailableReviewerSession(new DegradedPart("coding-review", "reviewer-session", ["a read-only reviewer run"])));
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IReviewResultSink>(services, new UnavailableReviewResultSink(new DegradedPart("coding-review", "review-sink", ["a destination for review reports"])));
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IReviewContextSources>(services, new UnavailableReviewContextSources(new DegradedPart("coding-review", "review-sources", ["pull request, task card, chat and check readers"])));
    }
}
