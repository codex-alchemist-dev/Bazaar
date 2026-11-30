using Cdax.Settings;

namespace Bazaar.Server.Privacy;

/// <summary>
/// <c>privacy.profile</c> and <c>privacy.overlays</c> (doc 32, Settings table). Install scope, owner-changed, owner approval on every
/// change; the doc marks both "needs counsel". Defaults are the doc's: <c>personal</c> and all three overlays. A value outside the
/// documented set is refused. <c>privacy.owner_dm_read_marker</c> stays with the GC settings.
/// </summary>
public static class PrivacySettings
{
    public static readonly SettingKey<string> Profile = new(
        PrivacySettingNames.Profile, PrivacySettingNames.ProfilePersonal, SettingScope.Install, SettingRole.Owner,
        "Privacy profile: personal (one person) or company-global (several human members). Changing it needs the owner's approval and counsel review.",
        ApprovalTier.Tier2,
        validate: CheckProfile);

    public static readonly SettingKey<IReadOnlyList<string>> Overlays = new(
        PrivacySettingNames.Overlays, PrivacySettingNames.AllOverlays, SettingScope.Install, SettingRole.Owner,
        "Regional privacy overlays in force: eu-uk, california, philippines. Changing the list needs the owner's approval and counsel review.",
        ApprovalTier.Tier2,
        validate: CheckOverlays);

    public static IReadOnlyList<SettingDefinition> All { get; } = [Profile, Overlays];

    internal static string? CheckProfile(string value) =>
        PrivacySettingNames.Profiles.Contains(value, StringComparer.Ordinal)
            ? null
            : $"must be one of {string.Join(", ", PrivacySettingNames.Profiles)}.";

    internal static string? CheckOverlays(IReadOnlyList<string> values)
    {
        var unknown = values.FirstOrDefault(v => !PrivacySettingNames.AllOverlays.Contains(v, StringComparer.Ordinal));
        if (unknown is not null)
        {
            return $"unknown overlay '{unknown}'; allowed: {string.Join(", ", PrivacySettingNames.AllOverlays)}.";
        }

        return values.Distinct(StringComparer.Ordinal).Count() == values.Count ? null : "must not repeat an overlay.";
    }
}
