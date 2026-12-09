namespace Bazaar.Host.Database;

/// <summary>The one-instance guard (doc 03 startup step 3): a lock on a dedicated connection, held until the host stops.</summary>
public interface IInstanceLock : IAsyncDisposable
{
    /// <summary>True while this process holds the lock and its connection is open.</summary>
    bool IsHeld { get; }

    /// <summary>Takes the lock without waiting. Returns false when another instance holds it.</summary>
    Task<bool> TryAcquireAsync(CancellationToken ct);

    /// <summary>
    /// Proves the lock is still held, not just that a connection object exists. A lost lock (database restart, killed backend) is re-acquired
    /// when nobody else took it; the default checks <see cref="IsHeld"/> only.
    /// </summary>
    Task<InstanceLockStatus> VerifyAsync(CancellationToken ct) =>
        Task.FromResult(IsHeld ? InstanceLockStatus.Held : InstanceLockStatus.DatabaseUnavailable);
}

/// <summary>Result of <see cref="IInstanceLock.VerifyAsync"/>.</summary>
public enum InstanceLockStatus
{
    /// <summary>This process holds the lock.</summary>
    Held,

    /// <summary>The lock was lost and another instance holds it now: this process must stop.</summary>
    TakenByAnother,

    /// <summary>The lock is not held and the database cannot be reached to take it again; keep trying.</summary>
    DatabaseUnavailable,
}
