using System.Globalization;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.CodingRunner;

namespace Bazaar.RyuseiFuda.CardLinks;

/// <summary>Adds a commit link to a card. The seam keeps the observer testable without a database.</summary>
public interface ICardCommitLinker
{
    /// <summary>Links <paramref name="sha"/> to <paramref name="taskId"/>. A refused or repeated link changes nothing.</summary>
    Task LinkAsync(Guid taskId, string sha, CancellationToken cancellationToken);
}

/// <summary>The linker over <see cref="TaskService.AddLinkAsync"/>, as the system actor.</summary>
/// <param name="tasks">Resolves the task service on first use, so no dependency cycle forms.</param>
public sealed class TaskServiceCardCommitLinker(Func<TaskService> tasks) : ICardCommitLinker
{
    /// <inheritdoc />
    public async Task LinkAsync(Guid taskId, string sha, CancellationToken cancellationToken) =>
        await tasks().AddLinkAsync(taskId, TaskLinkKind.Commit, sha, TaskActor.SystemActor, cancellationToken).ConfigureAwait(false);
}

/// <summary>Adds a <c>pr</c> link to a card. The seam keeps the observer testable without a database.</summary>
public interface ICardPrLinker
{
    /// <summary>Links the pull request <paramref name="prRef"/> (<c>owner/repo#number</c>) to <paramref name="taskId"/>. A refused or repeated link changes nothing.</summary>
    Task LinkAsync(Guid taskId, string prRef, CancellationToken cancellationToken);
}

/// <summary>The linker over <see cref="TaskService.AddLinkAsync"/>, as the system actor.</summary>
/// <param name="tasks">Resolves the task service on first use, so no dependency cycle forms.</param>
public sealed class TaskServiceCardPrLinker(Func<TaskService> tasks) : ICardPrLinker
{
    /// <inheritdoc />
    public async Task LinkAsync(Guid taskId, string prRef, CancellationToken cancellationToken) =>
        await tasks().AddLinkAsync(taskId, TaskLinkKind.Pr, prRef, TaskActor.SystemActor, cancellationToken).ConfigureAwait(false);
}

/// <summary>
/// Reads the card from the branch name: a per-task worktree's branch is <c>agent/&lt;task id&gt;</c> with the id in the 32 digit form
/// (doc 17, "Default repo and per-task worktree flow"). Any other branch, and any id that is not a card, is ignored.
/// </summary>
/// <param name="linker">Adds the link.</param>
public sealed class CardCommitObserver(ICardCommitLinker linker) : ICommitObserver
{
    private const string _prefix = "agent/";

    /// <inheritdoc />
    public async Task OnCommitAsync(string agentId, string branch, string sha, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(branch);
        ArgumentNullException.ThrowIfNull(sha);
        if (!branch.StartsWith(_prefix, StringComparison.Ordinal))
        {
            return;
        }

        var slug = branch[_prefix.Length..];
        if (slug.Length != 32 || !Guid.TryParseExact(slug, "N", out var taskId) || taskId.ToString("N", CultureInfo.InvariantCulture) != slug)
        {
            return;
        }

        await linker.LinkAsync(taskId, sha, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Links the draft pull request to the card the branch belongs to (doc 12, "Pull request links" [PROPOSED]). The card comes from the branch
/// name as for commits. The pull request reference <c>owner/repo#number</c> is read from the host-built URL, whose last four segments are
/// <c>owner/repo/pull/number</c>; a URL of any other shape, a branch that is not a card's and a link the card already has change nothing.
/// </summary>
/// <param name="linker">Adds the link.</param>
public sealed class CardDraftPrObserver(ICardPrLinker linker) : IDraftPrObserver
{
    private const string _prefix = "agent/";

    /// <inheritdoc />
    public async Task OnDraftPrAsync(string agentId, string branch, int number, string url, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(branch);
        ArgumentNullException.ThrowIfNull(url);
        if (!branch.StartsWith(_prefix, StringComparison.Ordinal))
        {
            return;
        }

        var slug = branch[_prefix.Length..];
        if (slug.Length != 32 || !Guid.TryParseExact(slug, "N", out var taskId) || taskId.ToString("N", CultureInfo.InvariantCulture) != slug)
        {
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 4 || segments[^2] != "pull" || !int.TryParse(segments[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var urlNumber) || urlNumber != number)
        {
            return;
        }

        await linker.LinkAsync(taskId, $"{segments[^4]}/{segments[^3]}#{number.ToString(CultureInfo.InvariantCulture)}", cancellationToken).ConfigureAwait(false);
    }
}
