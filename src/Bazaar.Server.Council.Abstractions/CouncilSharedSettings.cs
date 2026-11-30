using Cdax.Settings;

namespace Bazaar.Server.Council;

/// <summary>Motion classes that go to the owner unless unanimous (doc 25 <c>council.bigger_change_classes</c>, shared with 07 and 10).</summary>
public enum BiggerChangeClass
{
    NewAgent,
    ToolGrant,
    Promotion,
    Retirement,
    ModelWhitelistChange,
}

/// <summary>
/// The two Council keys other modules also read (doc 10 and doc 25). The Council module's own <c>CouncilSettings</c> lists them as
/// registered elsewhere; this class is where they are registered, so the registry sees each name once.
/// </summary>
public static class CouncilSharedSettings
{
    public static readonly SettingKey<IReadOnlyList<BiggerChangeClass>> BiggerChangeClassesKey = new(
        "council.bigger_change_classes", [BiggerChangeClass.NewAgent, BiggerChangeClass.ToolGrant], SettingScope.Install, SettingRole.Operator,
        "Motion classes that need a unanimous vote or the owner. Council may propose changes; the owner approves them.",
        ApprovalTier.Tier2);

    public static readonly SettingKey<decimal> FollowupDissentShareKey = new(
        "council.followup_dissent_share", 0.33m, SettingScope.Install, SettingRole.Operator,
        "Share of non-abstaining ballots against the decided choice that sends a high-impact ordinary motion to follow-up. From 0 to 1; 1 never triggers.",
        validate: CheckShare);

    public static IReadOnlyList<SettingDefinition> All { get; } = [BiggerChangeClassesKey, FollowupDissentShareKey];

    private static string? CheckShare(decimal value) =>
        value is >= 0m and <= 1m ? null : $"must be from 0 to 1; got {value}.";
}
