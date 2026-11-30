using System.Runtime.ExceptionServices;

namespace Bazaar.Server.Vault.Writes;

/// <summary>
/// Fans one landed commit out to every registered <see cref="IVaultCommitObserver"/> (the index, the Twin adapter and any other
/// module that follows the Vault). Every observer runs even when an earlier one fails, so one broken follower never blinds the
/// others; failures are rethrown together afterwards, because the writer treats a failed observer as "commit stays, catch up later".
/// </summary>
public sealed class CompositeVaultCommitObserver(IEnumerable<IVaultCommitObserver> observers) : IVaultCommitObserver
{
    private readonly IVaultCommitObserver[] _observers = [.. observers];

    /// <summary>True when no observer is registered, so the writer can skip the hook.</summary>
    public bool IsEmpty => _observers.Length == 0;

    public async Task OnCommitAsync(string oldCommit, string newCommit, CancellationToken ct)
    {
        List<Exception>? failures = null;
        foreach (var observer in _observers)
        {
            try
            {
                await observer.OnCommitAsync(oldCommit, newCommit, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                (failures ??= []).Add(ex);
            }
        }

        if (failures is { Count: 1 })
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        if (failures is { Count: > 1 })
        {
            throw new AggregateException(failures);
        }
    }
}

/// <summary>An observer that does nothing; stands in for a follower whose needs are missing.</summary>
internal sealed class NoVaultCommitObserver : IVaultCommitObserver
{
    public static NoVaultCommitObserver Instance { get; } = new();

    public Task OnCommitAsync(string oldCommit, string newCommit, CancellationToken ct) => Task.CompletedTask;
}
