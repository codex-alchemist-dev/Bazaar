using Cdax.Settings;

namespace Bazaar.Server.HardwareProbe;

/// <summary>An operator's pin for one tier axis. <see cref="None"/> means the table decides (doc 74 section 5.3).</summary>
public enum TierOverride
{
    /// <summary>No pin.</summary>
    None,

    /// <summary>Pin to floor.</summary>
    Floor,

    /// <summary>Pin to light.</summary>
    Light,

    /// <summary>Pin to standard.</summary>
    Standard,

    /// <summary>Pin to heavy.</summary>
    Heavy,

    /// <summary>Pin to max.</summary>
    Max,
}

/// <summary>
/// The <c>hardware.*</c> setting keys (doc 74 section 6.6). All install scope and operator-changed, with the safe default for
/// something the design left open (CLAUDE.md configurability rule). They live here, in the Abstractions, so the report import provider
/// reads the same definitions the probe module registers.
/// </summary>
public static class HardwareSettings
{
    /// <summary>Most report import paths an operator may list.</summary>
    public const int MaxReportPaths = 16;

    /// <summary>Hours between scheduled re-probes. 0 disables the schedule, not the start or trigger probes.</summary>
    public static readonly SettingKey<int> ReprobeHours = new(
        "hardware.reprobe_hours", 24, SettingScope.Install, SettingRole.Operator,
        "Hours between scheduled hardware re-probes. 0 turns the schedule off; probes at start and on triggers still run.",
        validate: v => v is < 0 or > 8760 ? "must be 0 to 8760." : null);

    /// <summary>Consent for the CPU-Z and HWiNFO report import (doc 74 section 5.4). Off by default.</summary>
    public static readonly SettingKey<bool> ReportImportEnabled = new(
        "hardware.report_import.enabled", false, SettingScope.Install, SettingRole.Operator,
        "Allow importing CPU-Z and HWiNFO text reports to correct GPU facts. Off until the operator consents.");

    /// <summary>The directories the report import may read. Empty reads nothing.</summary>
    public static readonly SettingKey<IReadOnlyList<string>> ReportImportPaths = new(
        "hardware.report_import.paths", [], SettingScope.Install, SettingRole.Operator,
        "Directories the report import reads, and nothing else. Empty reads nothing.",
        validate: CheckPaths);

    /// <summary>The lowest drift severity sent to notification channels.</summary>
    public static readonly SettingKey<DriftSeverity> DriftNotifySeverity = new(
        "hardware.drift.notify_severity", DriftSeverity.Warn, SettingScope.Install, SettingRole.Operator,
        "Lowest hardware drift severity sent to channels and the issue filer. Every event is still stored and audited.");

    /// <summary>One override key per axis (doc 74 section 5.3). They pin this server's own tiers; other devices pin through the probe service.</summary>
    public static IReadOnlyList<SettingKey<TierOverride>> TierOverrides { get; } =
    [
        OverrideKey(HardwareAxis.Compute), OverrideKey(HardwareAxis.Memory), OverrideKey(HardwareAxis.Graphics),
        OverrideKey(HardwareAxis.Accelerator), OverrideKey(HardwareAxis.Storage), OverrideKey(HardwareAxis.Virtualization),
    ];

    /// <summary>Every key of this module.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
        [ReprobeHours, ReportImportEnabled, ReportImportPaths, DriftNotifySeverity, .. TierOverrides];

    /// <summary>The override key name of an axis.</summary>
    public static string OverrideName(HardwareAxis axis) => "hardware.tier.override." + axis.ToString().ToLowerInvariant();

    /// <summary>The override key of an axis.</summary>
    public static SettingKey<TierOverride> OverrideKeyOf(HardwareAxis axis) => TierOverrides[(int)axis];

    private static SettingKey<TierOverride> OverrideKey(HardwareAxis axis) => new(
        OverrideName(axis), TierOverride.None, SettingScope.Install, SettingRole.Operator,
        $"Pins the {axis.ToString().ToLowerInvariant()} tier of this server. The heuristic can be wrong; a pin changes advice and defaults only and never raises a ledger capacity.");

    private static string? CheckPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count > MaxReportPaths)
        {
            return $"at most {MaxReportPaths} paths.";
        }

        foreach (var p in paths)
        {
            if (p.Length is 0 or > 1024 || p.Any(char.IsControl))
            {
                return "each path is 1 to 1024 characters with no control characters.";
            }

            if (p.Split('/', '\\').Contains(".."))
            {
                return "a path must not contain '..'.";
            }
        }

        return null;
    }
}
