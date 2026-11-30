using Bazaar.Degradation;
using Bazaar.Server.Subagents;

namespace Bazaar.Server.CodingWorkspace;

/// <summary>
/// The worktree allocator used while the git service is not installed. No worktree is handed out, so a subagent that needs one fails
/// with <see cref="PartUnavailableException"/>. Releasing a lease is a no-op because none was ever allocated.
/// </summary>
internal sealed class UnavailableSubagentWorktreeAllocator(DegradedPart part) : ISubagentWorktreeAllocator
{
    /// <inheritdoc />
    public Task<WorktreeLease> AllocateAsync(WorktreeAllocation request, CancellationToken cancellationToken) =>
        Task.FromException<WorktreeLease>(new PartUnavailableException(part));

    /// <inheritdoc />
    public Task ReleaseAsync(WorktreeLease lease, CancellationToken cancellationToken) => Task.CompletedTask;
}
