using Cdax.Settings;

namespace Bazaar.Server.GeneticMemory.Abstractions;

/// <summary>The Genetic Memory Transfer keys of doc 25 and doc 08. The module owns them; the host's registry concatenates <see cref="All"/>.</summary>
public static class GmtSettings
{
    public static readonly SettingKey<GmtReviewer> LessonReviewerKey = new(
        "gmt.lesson_reviewer", GmtReviewer.Architect, SettingScope.Install, SettingRole.Operator,
        "Who reviews Genetic Memory Transfer lesson candidates. Tool grants and charter text always go to the owner.",
        ApprovalTier.Tier2);

    public static IReadOnlyList<SettingDefinition> All { get; } = [LessonReviewerKey];
}
