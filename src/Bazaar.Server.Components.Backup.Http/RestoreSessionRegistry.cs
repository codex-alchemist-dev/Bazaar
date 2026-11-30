using Bazaar.Server.Components.Backup.Restore;

namespace Bazaar.Server.Components.Backup.Http;

/// <summary>One restore the server runs: the wizard, the recovery case it is bound to, and how it ended.</summary>
internal sealed class RestoreSession(RestoreWizard wizard, string recoveryCaseId)
{
    public RestoreWizard Wizard { get; } = wizard;

    public string RecoveryCaseId { get; } = recoveryCaseId;

    /// <summary>The result of <see cref="RestoreWizard.RunAsync"/>, once it returned.</summary>
    public RestoreWizardOutcome? Outcome { get; set; }

    /// <summary>True when the run ended with an exception instead of an outcome. Writes stay off.</summary>
    public bool Crashed { get; set; }

    /// <summary>When the session was first seen finished.</summary>
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>True while the restore needs the server's attention: starting, running, or waiting for the owner.</summary>
    public bool IsActive => !Crashed && Wizard.State is RestoreState.NotStarted or RestoreState.Running or RestoreState.AwaitingOwnerConfirmation;
}

/// <summary>Why <see cref="RestoreSessionRegistry.TryAdd"/> refused.</summary>
internal enum RestoreAddResult
{
    Added,
    InProgress,
    IdTaken,
}

/// <summary>
/// Keeps the running wizard by restore id. One restore at a time: while one is starting, running or waiting for the owner's
/// confirmation, no other can start. Finished entries expire after the configured retention, and the registry is bounded.
/// </summary>
public sealed class RestoreSessionRegistry(TimeProvider time, RestoreRouteOptions options)
{
    private readonly object _lock = new();
    private readonly Dictionary<string, RestoreSession> _sessions = new(StringComparer.Ordinal);

    internal bool HasActive()
    {
        lock (_lock)
        {
            Prune();
            return _sessions.Values.Any(s => s.IsActive);
        }
    }

    internal RestoreAddResult TryAdd(RestoreSession session)
    {
        lock (_lock)
        {
            Prune();
            if (_sessions.Values.Any(s => s.IsActive))
            {
                return RestoreAddResult.InProgress;
            }

            if (_sessions.ContainsKey(session.Wizard.RestoreId))
            {
                return RestoreAddResult.IdTaken;
            }

            while (_sessions.Count >= Math.Max(1, options.MaxEntries))
            {
                var oldest = _sessions.OrderBy(p => p.Value.FinishedAt ?? DateTimeOffset.MinValue).First().Key;
                _sessions.Remove(oldest);
            }

            _sessions[session.Wizard.RestoreId] = session;
            return RestoreAddResult.Added;
        }
    }

    internal RestoreSession? Find(string restoreId)
    {
        lock (_lock)
        {
            Prune();
            return _sessions.GetValueOrDefault(restoreId);
        }
    }

    // Call under the lock. Stamps finished sessions the first time they are seen, and drops those past the retention.
    private void Prune()
    {
        var now = time.GetUtcNow();
        foreach (var (id, session) in _sessions.ToArray())
        {
            if (session.IsActive)
            {
                continue;
            }

            session.FinishedAt ??= now;
            if (now - session.FinishedAt.Value >= options.FinishedRetention)
            {
                _sessions.Remove(id);
            }
        }
    }
}
