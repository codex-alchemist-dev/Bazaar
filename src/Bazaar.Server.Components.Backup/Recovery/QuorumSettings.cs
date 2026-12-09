namespace Bazaar.Server.Components.Backup.Recovery;

/// <summary>
/// Operator settings for the owner recovery quorum (doc 48 section 7: k, n and the time lock are OPEN, so they are
/// settings; DECISIONS-LOG round 13). Binds from <c>Bazaar:Backup:OwnerRecovery</c>. The shipped values equal
/// <see cref="QuorumPolicy.Default"/>, the most protective documented option; <see cref="ToPolicy"/> applies the
/// floors (k = 1 refused when n &gt; 1, lock at least 24 hours) and so a setting can tighten but never loosen.
/// </summary>
public sealed record QuorumSettings
{
    /// <summary>The configuration section path.</summary>
    public const string SectionName = "Bazaar:Backup:OwnerRecovery";

    /// <summary>Number of backup owners (n).</summary>
    public int BackupOwnerCount { get; init; } = QuorumPolicy.Default.BackupOwnerCount;

    /// <summary>Shares needed to recover (k).</summary>
    public int Threshold { get; init; } = QuorumPolicy.Default.Threshold;

    /// <summary>Time lock in hours; owner devices can cancel during it.</summary>
    public int RecoveryTimeLockHours { get; init; } = (int)QuorumPolicy.Default.RecoveryTimeLock.TotalHours;

    /// <summary>
    /// PROPOSED (doc 48 section 7a), off by default: seal the recovery bundle under the passphrase key mixed with the quorum secret, so
    /// opening it needs the passphrase and k shares. Turning it on without distributing shares makes the bundle unopenable.
    /// </summary>
    public bool SealBundleWithQuorumKey { get; init; }

    /// <summary>Builds the validated policy.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is below a floor or above a ceiling.</exception>
    public QuorumPolicy ToPolicy() => QuorumPolicy.Create(BackupOwnerCount, Threshold, TimeSpan.FromHours(RecoveryTimeLockHours));
}
