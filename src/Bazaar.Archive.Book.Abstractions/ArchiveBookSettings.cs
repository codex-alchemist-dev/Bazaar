using Bazaar.Server.Settings;
using Cdax.Settings;

namespace Bazaar.Archive.Book;

/// <summary>When the Archive writes a chapter (doc 25 <c>archive.chapter_cadence</c>).</summary>
public enum ChapterCadence
{
    ReleaseTag,
    Monthly,
    OnDemand,
}

/// <summary>
/// The Archive chapter-book keys of doc 25. The Archive book module owns them; the host's registry concatenates <see cref="All"/>.
/// The cold-storage module (<c>Bazaar.Archive</c>) shares only the name.
/// </summary>
public static class ArchiveBookSettings
{
    public static readonly SettingKey<IReadOnlyList<ChapterCadence>> ChapterCadenceKey = new(
        "archive.chapter_cadence", [ChapterCadence.ReleaseTag, ChapterCadence.Monthly], BazaarSettingScopes.Project, SettingRole.Owner,
        "When Archive chapters are written: at each release tag, monthly, or on demand.");

    public static readonly SettingKey<bool> IncludeHumanText = new(
        "archive.include_human_text", false, BazaarSettingScopes.Project, SettingRole.Owner,
        "Include human messages in the Archive, opted in per GC. Needs counsel review.",
        ApprovalTier.Tier2);

    public static readonly SettingKey<bool> IncludeCouncilReasons = new(
        "archive.include_council_reasons", true, BazaarSettingScopes.Project, SettingRole.Owner,
        "Include Council reasons in the Archive. Reasons appear only after the joint reveal; that rule is a floor enforced by the Archive generator.");

    public static IReadOnlyList<SettingDefinition> All { get; } = [ChapterCadenceKey, IncludeHumanText, IncludeCouncilReasons];
}
