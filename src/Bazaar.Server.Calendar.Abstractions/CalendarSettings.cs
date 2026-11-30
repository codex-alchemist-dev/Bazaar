using Cdax.Settings;

namespace Bazaar.Server.Calendar;

/// <summary>Which client a viewer sees calendar times in (doc 24 <c>calendar.display_timezone</c>).</summary>
public enum DisplayTimezone
{
    Viewer,
    Agent,
}

/// <summary>
/// The <c>calendar.*</c> settings from doc 24 ("MOVED TO SETTINGS" and the settings table). Defaults match the doc. Changes
/// are audited like every setting. <c>calendar.vacation_confirmer</c> needs owner approval (Tier 2), as the doc table says.
/// </summary>
public static class CalendarSettings
{
    /// <summary>The Bazaar <c>project</c> scope level. The catalogue entry lives in <c>BazaarSettingScopes</c> (Bazaar.Settings.Composition); this assembly cannot reference it, and scope equality is by name.</summary>
    private static readonly SettingScope _projectScope = SettingScope.Parse("project");

    public static readonly SettingKey<VacationConfirmer> VacationConfirmerKey = new(
        "calendar.vacation_confirmer", VacationConfirmer.Owner, _projectScope, SettingRole.Owner,
        "Who confirms a vacation request: the owner, or the project lead.", ApprovalTier.Tier2);

    public static readonly SettingKey<ReleaseCreators> ReleaseCreatorsKey = new(
        "calendar.release_creators", ReleaseCreators.OwnerOrProjectLead, _projectScope, SettingRole.Owner,
        "Who may create release and milestone events: the owner, or the owner or project lead.");

    public static readonly SettingKey<DisplayTimezone> DisplayTimezoneKey = new(
        "calendar.display_timezone", DisplayTimezone.Viewer, SettingScope.Install, SettingRole.Operator,
        "Timezone for calendar times: the viewer's own, or the agent's. Each viewer may choose this on their client.");

    public static IReadOnlyList<SettingDefinition> All { get; } =
        [VacationConfirmerKey, ReleaseCreatorsKey, DisplayTimezoneKey];
}

/// <summary>
/// What the calendar read route (doc 24 section 5) reports besides events. The composition root reads
/// <c>calendar.display_timezone</c> from the settings store and registers it; without a registration the default applies.
/// </summary>
public sealed record CalendarReadOptions(DisplayTimezone DisplayTimezone = DisplayTimezone.Viewer);
