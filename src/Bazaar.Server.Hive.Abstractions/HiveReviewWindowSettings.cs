using Cdax.Settings;

namespace Bazaar.Server.Hive.Abstractions;

/// <summary>The Hive review window key of doc 25. <c>hive.grants</c> and <c>hive.allowed_kinds</c> belong to doc 08, not here.</summary>
public static class HiveReviewWindowSettings
{
    public static readonly SettingKey<int> GrantReviewDays = new(
        "hive.grant_review_days", 30, SettingScope.Install, SettingRole.Owner,
        "Days a nightly batch of Hive lessons waits for review before it is copied automatically. 0 keeps every batch under review.",
        ApprovalTier.Tier2, validate: value => value is >= 0 and <= 365 ? null : $"must be from 0 to 365; got {value}.");

    public static IReadOnlyList<SettingDefinition> All { get; } = [GrantReviewDays];
}
