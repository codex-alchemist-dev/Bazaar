namespace Bazaar.Server.Community.Blocklist;

/// <summary>
/// Targets that community actions must never reach again (doc 36, "Rate limits, audit and takedown"). Entries are
/// added, never removed: code has no remove operation, and reopening a target is an owner decision.
/// </summary>
public interface ITargetBlocklist
{
    /// <summary>True when the platform and target pair is on the list.</summary>
    Task<bool> IsBlockedAsync(string platform, string targetRef, CancellationToken ct = default);

    /// <summary>
    /// Adds the target. Adding a target that is already listed changes nothing. The first reason and adder are kept.
    /// </summary>
    Task AddAsync(string platform, string targetRef, string reason, string addedBy, CancellationToken ct = default);
}

/// <summary>Process-local blocklist. Thread-safe; cleared when the process restarts. Used by tests and by hosts without a database.</summary>
public sealed class InMemoryTargetBlocklist : ITargetBlocklist
{
    private readonly object _gate = new();
    private readonly Dictionary<(string Platform, string TargetRef), string> _entries = new();

    /// <inheritdoc />
    public Task<bool> IsBlockedAsync(string platform, string targetRef, CancellationToken ct = default)
    {
        ValidateKey(platform, targetRef);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(_entries.ContainsKey((platform, targetRef)));
        }
    }

    /// <inheritdoc />
    public Task AddAsync(string platform, string targetRef, string reason, string addedBy, CancellationToken ct = default)
    {
        ValidateKey(platform, targetRef);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason, nameof(reason));
        ArgumentException.ThrowIfNullOrWhiteSpace(addedBy, nameof(addedBy));
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _entries.TryAdd((platform, targetRef), reason);
        }
        return Task.CompletedTask;
    }

    internal static void ValidateKey(string platform, string targetRef)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(platform, nameof(platform));
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRef, nameof(targetRef));
    }
}
