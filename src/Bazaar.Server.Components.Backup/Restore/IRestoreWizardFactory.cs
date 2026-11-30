using Bazaar.Server.Components.Backup.Recovery;

namespace Bazaar.Server.Components.Backup.Restore;

/// <summary>
/// Builds the <see cref="RestoreWizard"/> for one restore. The wizard needs ten ports that are contract only today, so the host
/// composition that owns real ones registers this factory; without it every restore route answers 503 (fail closed). Contract only.
/// </summary>
public interface IRestoreWizardFactory
{
    /// <summary>
    /// Creates a new wizard whose <see cref="RestoreWizard.RestoreId"/> is <paramref name="restoreId"/>. It may throw when a port is
    /// missing; the caller treats any exception as "restore unavailable" and never reports its text.
    /// </summary>
    RestoreWizard Create(string restoreId);
}

/// <summary>
/// Finds the owner recovery case (doc 48 section 7) a restore was bound to, for the final write confirmation. The wizard checks the
/// case itself (completed, quorum met, bound to this restore); this port only loads it. Contract only: no store of recovery cases
/// exists yet, so without an implementation writes can never be confirmed through the route.
/// </summary>
public interface IRestoreRecoveryCaseSource
{
    /// <summary>Returns the case, or null when it is unknown.</summary>
    Task<RecoveryCase?> FindAsync(string caseId, CancellationToken ct);
}
