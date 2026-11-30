namespace Bazaar.WebAuthn.Parsing;

/// <summary>
/// The per-caller rules the shared parsers cannot decide: whether a synced (backed-up) credential is acceptable, whether the backup
/// flags must be consistent, and which origins are acceptable. Sign-in allows synced passkeys and an operator origin list; the
/// biometric factor refuses synced credentials and accepts only its own device origin.
/// </summary>
public sealed record WebAuthnPolicy
{
    /// <summary>When false, a credential whose backup-eligible or backup-state flag is set is refused.</summary>
    public bool AllowSyncedCredentials { get; init; }

    /// <summary>When true, backup-state set without backup-eligible is refused (the spec forbids it).</summary>
    public bool RequireBackupFlagConsistency { get; init; } = true;

    /// <summary>Decides whether the client data origin is acceptable. Supplied by the caller; the parser never reads configuration.</summary>
    public required Func<string?, bool> IsOriginAllowed { get; init; }
}

/// <summary>The outcome of the backup-flag rules under a <see cref="WebAuthnPolicy"/>.</summary>
public enum BackupFlagResult
{
    /// <summary>The flags are acceptable under the policy.</summary>
    Accepted,

    /// <summary>A synced credential, and the policy does not allow one.</summary>
    SyncedNotAllowed,

    /// <summary>Backup-state is set without backup-eligible.</summary>
    InconsistentBackupFlags,
}

public static class WebAuthnBackupFlags
{
    /// <summary>Applies the backup-flag rules. The synced check runs first, so a strict policy reports every synced credential as <see cref="BackupFlagResult.SyncedNotAllowed"/>.</summary>
    public static BackupFlagResult Evaluate(AuthenticatorData data, WebAuthnPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (data.Synced && !policy.AllowSyncedCredentials)
        {
            return BackupFlagResult.SyncedNotAllowed;
        }

        if (policy.RequireBackupFlagConsistency && data.BackupState && !data.BackupEligible)
        {
            return BackupFlagResult.InconsistentBackupFlags;
        }

        return BackupFlagResult.Accepted;
    }
}
