using Cdax.Settings;

namespace Bazaar.Server.Reimport;

/// <summary>The only value of <c>reimport.auto_resolve</c>: conflicts are never resolved automatically (doc 76 section 6.8).</summary>
public enum ReimportAutoResolve
{
    /// <summary>No automatic resolution. There is no other value.</summary>
    Off,
}

/// <summary>
/// The re-import settings (doc 76 section 6.8). Four keys are fixed by the design and cannot be loosened: a value other than the
/// documented one is rejected by the key's validator, however it arrives (CLAUDE.md configurability rule: DECIDED items and security
/// invariants are not settings).
/// </summary>
public static class ReimportSettings
{
    /// <summary>Round-trip providers always need a token.</summary>
    public static readonly SettingKey<bool> RequireToken = new(
        "reimport.require_token", true, SettingScope.Install, SettingRole.Operator,
        "A re-import must carry a verified round-trip token. Always true; it cannot be disabled.",
        validate: v => v ? null : "cannot be disabled.");

    /// <summary>Clean fields commit before conflicts are decided.</summary>
    public static readonly SettingKey<bool> CommitCleanFirst = new(
        "reimport.commit_clean_first", true, SettingScope.Install, SettingRole.Operator,
        "Write the clean fields of a re-import before its conflicts are decided. Conflicting fields keep ours until decided.");

    /// <summary>How long a session lives.</summary>
    public static readonly SettingKey<int> SessionTtlDays = new(
        "reimport.session_ttl_days", 30, SettingScope.Install, SettingRole.Operator,
        "Days a re-import session stays open for review.",
        validate: v => v < 1 ? "must be at least 1." : null);

    /// <summary>Grouped decisions need one explicit confirmation of the group.</summary>
    public static readonly SettingKey<bool> GroupConfirmRequired = new(
        "reimport.group_confirm_required", true, SettingScope.Install, SettingRole.Operator,
        "A grouped decision needs one explicit confirmation of exactly that group. Always true; it cannot be disabled.",
        validate: v => v ? null : "cannot be disabled.");

    /// <summary>Automatic resolution is off and has no other value.</summary>
    public static readonly SettingKey<ReimportAutoResolve> AutoResolve = new(
        "reimport.auto_resolve", ReimportAutoResolve.Off, SettingScope.Install, SettingRole.Operator,
        "Conflicts are never resolved automatically. The only value is off.",
        validate: v => v == ReimportAutoResolve.Off ? null : "the only value is off.");

    /// <summary>A decider may act for another member, always attributed.</summary>
    public static readonly SettingKey<bool> AllowOnBehalfOf = new(
        "reimport.allow_on_behalf_of", true, SettingScope.Install, SettingRole.Owner,
        "Allow a decision on behalf of another member (owner or a role the owner grants). It is always recorded as decider plus on-behalf-of.",
        ApprovalTier.Tier2);

    /// <summary>The most conflicts in one session.</summary>
    public static readonly SettingKey<int> MaxConflictsPerSession = new(
        "reimport.max_conflicts_per_session", 20000, SettingScope.Install, SettingRole.Operator,
        "The most conflicts one re-import session may hold. A larger diff is rejected.",
        validate: v => v < 100 ? "must be at least 100." : null);

    /// <summary>How long a Vault import branch is kept.</summary>
    public static readonly SettingKey<int> VaultBranchRetentionDays = new(
        "reimport.vault_branch_retention_days", 30, SettingScope.Install, SettingRole.Operator,
        "Days the import/<session> Vault branch is kept after a conflicting merge.",
        validate: v => v < 7 ? "must be at least 7." : null);

    /// <summary>Every key of the module.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
        [RequireToken, CommitCleanFirst, SessionTtlDays, GroupConfirmRequired, AutoResolve, AllowOnBehalfOf, MaxConflictsPerSession, VaultBranchRetentionDays];
}

/// <summary>The re-import module's contribution to the settings registry (doc 03).</summary>
public sealed class ReimportSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => ReimportSettings.All;
}

/// <summary>The shipped defaults as <see cref="IReimportSettings"/>, used until the host binds the settings registry.</summary>
public sealed record DefaultReimportSettings : IReimportSettings
{
    /// <inheritdoc />
    public bool CommitCleanFirst { get; init; } = ReimportSettings.CommitCleanFirst.Default;

    /// <inheritdoc />
    public int SessionTtlDays { get; init; } = ReimportSettings.SessionTtlDays.Default;

    /// <inheritdoc />
    public bool AllowOnBehalfOf { get; init; } = ReimportSettings.AllowOnBehalfOf.Default;

    /// <inheritdoc />
    public int MaxConflictsPerSession { get; init; } = ReimportSettings.MaxConflictsPerSession.Default;
}
