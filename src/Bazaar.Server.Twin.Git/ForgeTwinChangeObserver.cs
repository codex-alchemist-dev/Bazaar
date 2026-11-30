using Bazaar.Server.Git;
using Bazaar.Server.Twin;

namespace Bazaar.Server.Twin.Git;

/// <summary>
/// Tells the Twin that a project's repository changed on the forge (doc 25 Digital Twin: "PR merged, tag created, CI done").
/// A change in a repository no project is mapped to, or with no Twin installed, is ignored. A failed signal is quiet: the forge
/// event is already stored and the weekly full rebuild catches up.
/// </summary>
public sealed class ForgeTwinChangeObserver(TwinProjectRepos repos, Func<ITwinChangeSignal?> signal) : IForgeChangeObserver
{
    /// <inheritdoc />
    public async Task OnForgeChangeAsync(ForgeChange change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (repos.SlugOf(change.RepoFullName) is not { } slug || signal() is not { } twin)
        {
            return;
        }

        try
        {
            await twin.NotifyAsync(slug, KindOf(change.Kind), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The weekly full rebuild catches up; the signal never fails the forge delivery.
        }
    }

    /// <summary>The Twin's name for a forge change.</summary>
    public static TwinChangeKind KindOf(ForgeChangeKind kind) => kind switch
    {
        ForgeChangeKind.PullRequestMerged => TwinChangeKind.PullRequestMerged,
        ForgeChangeKind.CiCompleted => TwinChangeKind.CiCompleted,
        ForgeChangeKind.TagCreated => TwinChangeKind.TagCreated,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown forge change kind."),
    };
}
