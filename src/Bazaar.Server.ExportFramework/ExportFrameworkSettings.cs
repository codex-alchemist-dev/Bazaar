using Cdax.Settings;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// The export framework's keys (doc 76 section 5.5). All install scope. Floors are validators, so a value below one is rejected and
/// the shipped default is the doc's. <c>export.outbound_max_entries</c> is not in the doc's table: the doc requires an entry-count
/// check but gives no number, so it is an operator setting with a safe default (CLAUDE.md configurability rule).
/// </summary>
public static class ExportFrameworkSettings
{
    /// <summary>Most bytes one run may write. The doc's floor is "host storage", which a validator cannot know; the host's disk check owns it.</summary>
    public static readonly SettingKey<long> MaxRunBytes = new(
        "export.max_run_bytes", ExportFrameworkOptions.DefaultMaxRunBytes, SettingScope.Install, SettingRole.Operator,
        "Most bytes one export run may write. A run that passes it fails with run_too_large. Raising it is audited.",
        validate: value => value < 1 ? "must be at least 1." : null);

    /// <summary>Hours a finished run's files are kept.</summary>
    public static readonly SettingKey<int> RetentionHours = new(
        "export.retention_hours", ExportFrameworkOptions.DefaultRetentionHours, SettingScope.Install, SettingRole.Operator,
        "Hours a finished export run's files are kept before they are removed.",
        validate: value => value < ExportFrameworkOptions.MinRetentionHours ? $"must be at least {ExportFrameworkOptions.MinRetentionHours}." : null);

    /// <summary>Largest expansion ratio of an output archive.</summary>
    public static readonly SettingKey<int> OutboundMaxExpansionRatio = new(
        "export.outbound_max_expansion_ratio", ExportFrameworkOptions.DefaultMaxExpansionRatio, SettingScope.Install, SettingRole.Operator,
        "Largest allowed ratio of expanded to archive bytes in an export archive (the outbound archive-bomb check).",
        validate: value => value < ExportFrameworkOptions.MinMaxExpansionRatio ? $"must be at least {ExportFrameworkOptions.MinMaxExpansionRatio}." : null);

    /// <summary>Most entries in an output archive.</summary>
    public static readonly SettingKey<int> OutboundMaxEntries = new(
        "export.outbound_max_entries", ExportFrameworkOptions.DefaultMaxEntries, SettingScope.Install, SettingRole.Operator,
        "Most entries an export archive may hold (the outbound archive-bomb check).",
        validate: value => value < 1 ? "must be at least 1." : null);

    /// <summary>Days a round-trip token is accepted.</summary>
    public static readonly SettingKey<int> RoundTripTokenTtlDays = new(
        "export.round_trip_token_ttl_days", ExportFrameworkOptions.DefaultTokenTtlDays, SettingScope.Install, SettingRole.Operator,
        "Days a signed round-trip token stays valid for a re-import.",
        validate: value => value < ExportFrameworkOptions.MinTokenTtlDays ? $"must be at least {ExportFrameworkOptions.MinTokenTtlDays}." : null);

    /// <summary>A reference to the portability module's key. The value is owned there (doc 44); this key never decides on its own.</summary>
    public static readonly SettingKey<bool> AllowPlaintextPersonal = new(
        "export.allow_plaintext_personal", false, SettingScope.Install, SettingRole.Owner,
        "Reference to portability.export.allow_plaintext_personal, which owns the value (doc 44). Owner approval is always needed to change it.",
        ApprovalTier.Tier2);

    /// <summary>Every key of the module.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
        [MaxRunBytes, RetentionHours, OutboundMaxExpansionRatio, OutboundMaxEntries, RoundTripTokenTtlDays, AllowPlaintextPersonal];
}

/// <summary>The export framework's contribution to the settings registry (doc 03).</summary>
public sealed class ExportFrameworkSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => ExportFrameworkSettings.All;
}
