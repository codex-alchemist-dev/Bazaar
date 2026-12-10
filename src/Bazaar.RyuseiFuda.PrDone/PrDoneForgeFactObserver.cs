using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Git;

namespace Bazaar.RyuseiFuda.PrDone;

/// <summary>Moves every card linked to a merged pull request to Done. The seam keeps the observer testable without a database.</summary>
public interface IMergedPrCardMover
{
    /// <summary>Moves the Review cards linked to <paramref name="prRef"/> (<c>owner/repo#number</c>) to Done and returns how many moved.</summary>
    Task<int> MoveAsync(string prRef, CancellationToken cancellationToken);
}

/// <summary>The mover over <see cref="TaskService.PrMergedAsync"/>: the one place a PR card reaches Done.</summary>
/// <param name="tasks">Resolves the task service when a PR merges.</param>
public sealed class TaskServiceMergedPrCardMover(Func<TaskService> tasks) : IMergedPrCardMover
{
    /// <inheritdoc />
    public async Task<int> MoveAsync(string prRef, CancellationToken cancellationToken)
    {
        var outcomes = await tasks().PrMergedAsync(prRef, cancellationToken).ConfigureAwait(false);
        return outcomes.Count(o => o.Result.Status == TransitionStatus.Applied);
    }
}

/// <summary>
/// Turns a <see cref="PrMerged"/> fact from the <c>github</c> provider into a card move. Every other fact and every other provider is ignored,
/// because the <c>pr</c> link reference has no provider part and only the GitHub <c>owner/repo#number</c> form is valid (doc 12).
/// </summary>
/// <param name="mover">Moves the linked cards.</param>
public sealed class PrDoneForgeFactObserver(IMergedPrCardMover mover) : IForgePrFactObserver
{
    private const string _provider = "github";

    /// <inheritdoc />
    public async Task OnPrFactAsync(ForgePrFact fact, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fact);
        if (fact is not PrMerged merged || !string.Equals(merged.Provider, _provider, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await mover.MoveAsync($"{merged.RepoFullName}#{merged.Number}", ct).ConfigureAwait(false);
    }
}
