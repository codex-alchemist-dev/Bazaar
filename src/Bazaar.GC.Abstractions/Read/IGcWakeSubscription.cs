namespace Bazaar.Server.Gc.Read;

/// <summary>
/// One consumer's view of GC wake-ups. A hint is only a wake-up: read the log from your cursor. Dispose it to stop.
/// </summary>
public interface IGcWakeSubscription : IDisposable
{
    /// <summary>Takes whatever is pending without waiting, or null when nothing is.</summary>
    GcWake? TryTake();

    /// <summary>Waits up to <paramref name="timeout"/> for a wake; null on timeout.</summary>
    Task<GcWake?> WaitAsync(TimeSpan timeout, TimeProvider time, CancellationToken ct);
}
