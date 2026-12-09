using Cdax.Settings;

namespace Bazaar.Server.OwnerRecovery;

/// <summary>
/// The owner recovery quorum as registry settings (doc 48 sections 7 and 7a, PROPOSED), so the setup wizard can know the keys without
/// the module. They mirror the configuration section <c>Bazaar:Backup:OwnerRecovery</c> and carry the same shipped values as the
/// quorum policy (2 of 3, 72 hour lock). The checks here are per key; the rule that k is 1 only when n is 1 and at most n needs both
/// values, so the quorum policy applies it when the module builds the policy.
/// </summary>
public static class OwnerRecoverySettings
{
    private static Func<int, string?> Between(int min, int max) => v => v >= min && v <= max ? null : $"Must be from {min} to {max}.";

    public static readonly SettingKey<int> BackupOwnerCount = new(
        "backup.owner_recovery.backup_owner_count", 3, SettingScope.Install, SettingRole.Operator,
        "Number of backup owners (n) in the owner recovery quorum, 1 to 9.", validate: Between(1, 9));

    public static readonly SettingKey<int> Threshold = new(
        "backup.owner_recovery.threshold", 2, SettingScope.Install, SettingRole.Operator,
        "Shares needed to recover (k). With more than one backup owner, 1 is refused and k is at most n.", validate: Between(1, 9));

    public static readonly SettingKey<int> RecoveryTimeLockHours = new(
        "backup.owner_recovery.recovery_time_lock_hours", 72, SettingScope.Install, SettingRole.Operator,
        "Hours a recovery waits before it can complete, with owner devices able to cancel. 24 to 720; below 24 is refused.", validate: Between(24, 720));

    public static readonly SettingKey<bool> SealBundleWithQuorumKey = new(
        "backup.owner_recovery.seal_bundle_with_quorum_key", false, SettingScope.Install, SettingRole.Operator,
        "Seal the recovery bundle with the passphrase key mixed with the quorum secret, so opening it needs the passphrase and k shares. Turn it on only after the shares are distributed.");

    public static IReadOnlyList<SettingDefinition> All { get; } = [BackupOwnerCount, Threshold, RecoveryTimeLockHours, SealBundleWithQuorumKey];
}

/// <summary>The Owner Recovery module's contribution to the settings registry.</summary>
public sealed class OwnerRecoverySettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => OwnerRecoverySettings.All;
}
