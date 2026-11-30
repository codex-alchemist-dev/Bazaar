namespace Bazaar.Server.Privacy;

/// <summary>One regional overlay. <paramref name="CounselTopics"/> are the topics doc 32 lists "for counsel"; no legal wording is shipped.</summary>
public sealed record OverlayPreset(string Id, string Region, IReadOnlyList<string> CounselTopics)
{
    /// <summary>Always true: the content of every overlay needs counsel (doc 32 section 9).</summary>
    public bool CounselTextOpen { get; } = true;
}

/// <summary>One profile. <paramref name="JoinNoticeOnSecondHuman"/> is true for both: the notice follows the member count, not the profile.</summary>
public sealed record ProfilePreset(string Id, string Summary, bool JoinNoticeOnSecondHuman);

/// <summary>
/// The documented profile and overlay presets (doc 32 section 9, PROPOSED). Code constants only. The overlay topics are copied from
/// the doc's "For counsel" list; they name questions, not legal conclusions. Counsel wording is OPEN.
/// </summary>
public static class PrivacyPresets
{
    public static IReadOnlyList<ProfilePreset> Profiles { get; } =
    [
        new(PrivacySettingNames.ProfilePersonal, "One person's instance: one-person defaults.", true),
        new(PrivacySettingNames.ProfileCompanyGlobal, "Several human members: the stricter profile.", true),
    ];

    public static IReadOnlyList<OverlayPreset> Overlays { get; } =
    [
        new(PrivacySettingNames.OverlayEuUk, "EU and UK",
            ["lawful basis for employer reading of DMs", "Article 17(3) exceptions", "controller and processor roles with model providers", "transfers to US gateways"]),
        new(PrivacySettingNames.OverlayCalifornia, "California",
            ["employee data scope", "notices"]),
        new(PrivacySettingNames.OverlayPhilippines, "Philippines",
            ["Data Privacy Act sections 4 and 6", "NPC registration", "breach duties"]),
    ];

    /// <summary>The preset for <paramref name="id"/>, or null.</summary>
    public static OverlayPreset? FindOverlay(string id) => Overlays.FirstOrDefault(o => o.Id == id);

    /// <summary>The preset for <paramref name="id"/>, or null.</summary>
    public static ProfilePreset? FindProfile(string id) => Profiles.FirstOrDefault(p => p.Id == id);
}
