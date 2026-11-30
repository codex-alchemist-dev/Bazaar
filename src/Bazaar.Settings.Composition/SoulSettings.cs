using System.Text.Json.Serialization;

using Cdax.Settings;

namespace Bazaar.Server.Settings;


/// <summary>Who approves a lesson transfer (doc 07 <c>soul.lesson_transfer_approver</c>).</summary>
public enum SoulLessonTransferApprover
{
    Architect,
    Owner,
    Council,
}

/// <summary>Who approves a charter change (doc 07 <c>soul.charter_change_approver</c>).</summary>
public enum SoulCharterChangeApprover
{
    Owner,
    Architect,
}

/// <summary>How a retired Soul's history is kept (doc 07 <c>soul.retired_history</c>). Wire form keeps the table's hyphens.</summary>
public enum SoulRetiredHistory
{
    [JsonStringEnumMemberName("readonly-until-erasure")]
    ReadonlyUntilErasure,

    [JsonStringEnumMemberName("readonly-indefinite")]
    ReadonlyIndefinite,
}

/// <summary>
/// The <c>soul.*</c> settings from the doc 07 settings table ("### Settings"). Defaults match the table, which marks the shipped
/// default as the most protective option where it applies. Install scope; the operator may change each key. The approval and
/// "needs counsel" notes from the table are kept in each description; none of these keys carries a registry approval tier
/// because the table's approvals are still PROPOSED.
/// </summary>
public static class SoulSettings
{
    public static readonly SettingKey<decimal> PromotionPeerReviewWeight = new(
        "soul.promotion.peer_review_weight", 0m, SettingScope.Install, SettingRole.Operator,
        "How much peer review feeds Soul promotion, from 0 to 1. The default 0 means peer reviews only suggest specialty tags. " +
        "Change needs approval: Council vote (C32) [PROPOSED].",
        validate: CheckWeight);

    public static readonly SettingKey<SoulLessonTransferApprover> LessonTransferApprover = new(
        "soul.lesson_transfer_approver", SoulLessonTransferApprover.Architect, SettingScope.Install, SettingRole.Operator,
        "Who approves a lesson transfer: architect, owner or council. Change needs approval: owner [PROPOSED].");

    public static readonly SettingKey<SoulCharterChangeApprover> CharterChangeApprover = new(
        "soul.charter_change_approver", SoulCharterChangeApprover.Owner, SettingScope.Install, SettingRole.Operator,
        "Who approves a charter change: owner or architect. Change needs approval: owner [PROPOSED].");

    public static readonly SettingKey<SoulRetiredHistory> RetiredHistory = new(
        "soul.retired_history", SoulRetiredHistory.ReadonlyUntilErasure, SettingScope.Install, SettingRole.Operator,
        "How a retired Soul's history is kept: readonly-until-erasure or readonly-indefinite. " +
        "Change needs approval: owner [PROPOSED]; needs counsel.");

    public static readonly SettingKey<string> ExportLicence = new(
        "soul.export_licence", "none", SettingScope.Install, SettingRole.Operator,
        "Licence for exported Soul bundles: none, or an SPDX id chosen by the author. " +
        "Change needs approval: owner [PROPOSED]; needs counsel.",
        validate: CheckLicence);

    public static readonly SettingKey<bool> WhitelistChangeBigger = new(
        "soul.whitelist_change_bigger", true, SettingScope.Install, SettingRole.Operator,
        "Whether a whitelist change counts as a bigger change. Council may propose a change. " +
        "Change needs approval: Council vote (C32) [PROPOSED].");

    /// <summary>Every <c>soul.*</c> key from doc 07, in table order.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        PromotionPeerReviewWeight,
        LessonTransferApprover,
        CharterChangeApprover,
        RetiredHistory,
        ExportLicence,
        WhitelistChangeBigger,
    ];

    private static string? CheckWeight(decimal value) =>
        value is >= 0m and <= 1m ? null : $"must be from 0 to 1; got {value}.";

    /// <summary>"none", or an SPDX-style identifier: letters, digits, '-', '.' and '+' only.</summary>
    private static string? CheckLicence(string value)
    {
        if (value == "none")
            return null;
        if (value.Length == 0 || !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '+'))
            return "must be none or an SPDX licence id such as AGPL-3.0-only.";
        return null;
    }
}
