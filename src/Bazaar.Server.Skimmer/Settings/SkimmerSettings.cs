using Bazaar.Server.Settings;
using Bazaar.Server.Skimmer.Digest;
using Cdax.Settings;

namespace Bazaar.Server.Skimmer.Settings;

/// <summary>What the Skimmer does when its scorer is down (doc 13, <c>skimmer.outage_policy</c>). The wire form is the snake_case name.</summary>
public enum SkimmerOutagePolicy
{
    /// <summary>Only the rules decide; no message wakes on the scorer's behalf (the default).</summary>
    RulesOnly,

    /// <summary>Every message wakes its agents while the scorer is down. Costlier.</summary>
    WakeAll,
}

/// <summary>
/// The <c>skimmer.*</c> operator settings from docs/design/13 (settings table). Defaults match the doc. <c>skimmer.mode</c> and
/// <c>skimmer.scored_wake_cap_per_hour</c> are not registered here: doc 13 conflicts with CLAUDE.md on the starting mode, and with doc 06
/// on the scored cap. <c>lucky.*</c> belongs to doc 26. Those keys sit in <c>settings-doc-baseline.txt</c> until the owner decides.
/// </summary>
public static class SkimmerSettings
{
    /// <summary><c>skimmer.threshold_bp</c>. Relevance score, in basis points, at which a message wakes an agent.</summary>
    public static readonly SettingKey<int> ThresholdBpKey = new(
        "skimmer.threshold_bp", 7000, BazaarSettingScopes.Agent, SettingRole.Operator,
        "Relevance score, in basis points, at which a message wakes an agent.",
        approvalTier: ApprovalTier.Tier2, validate: BasisPoints);

    /// <summary><c>skimmer.mention_exempt_from_scored_cap</c>. Whether a mention skips the scored wake cap.</summary>
    public static readonly SettingKey<bool> MentionExemptFromScoredCapKey = new(
        "skimmer.mention_exempt_from_scored_cap", true, BazaarSettingScopes.Agent, SettingRole.Operator,
        "Whether a mention skips the scored wake cap.", approvalTier: ApprovalTier.Tier2);

    /// <summary><c>skimmer.dm_always_wakes</c>. Whether a direct message always wakes its agent.</summary>
    public static readonly SettingKey<bool> DmAlwaysWakesKey = new(
        "skimmer.dm_always_wakes", true, BazaarSettingScopes.Agent, SettingRole.Operator,
        "Whether a direct message always wakes its agent.", approvalTier: ApprovalTier.Tier2);

    /// <summary><c>skimmer.scorer_model</c>. Gateway model id that scores messages. Needs counsel: GC text leaves the install.</summary>
    public static readonly SettingKey<string> ScorerModelKey = new(
        "skimmer.scorer_model", "claude-haiku-5-5", SettingScope.Install, SettingRole.Operator,
        "Gateway model id that scores messages. Needs counsel review: message text leaves the install.",
        approvalTier: ApprovalTier.Tier2, validate: NonEmpty);

    /// <summary><c>skimmer.scorer_timeout_ms</c>. How long one scoring call may take before it falls back.</summary>
    public static readonly SettingKey<int> ScorerTimeoutMsKey = new(
        "skimmer.scorer_timeout_ms", 5000, SettingScope.Install, SettingRole.Operator,
        "How long one scoring call may take, in milliseconds, before it falls back.", validate: Positive);

    /// <summary><c>skimmer.forced_wake_after_minutes</c>. A message this old wakes its agents even when the scorer said no.</summary>
    public static readonly SettingKey<int> ForcedWakeAfterMinutesKey = new(
        "skimmer.forced_wake_after_minutes", 60, SettingScope.Install, SettingRole.Operator,
        "A message this many minutes old wakes its agents even when the scorer said no.",
        approvalTier: ApprovalTier.Tier2, validate: Positive);

    /// <summary><c>skimmer.outage_policy</c>. What happens while the scorer is down. Wake-all is costlier and needs owner approval.</summary>
    public static readonly SettingKey<SkimmerOutagePolicy> OutagePolicyKey = new(
        "skimmer.outage_policy", SkimmerOutagePolicy.RulesOnly, SettingScope.Install, SettingRole.Operator,
        "What happens while the scorer is down: rules only (the default), or wake every message. Wake-all needs the owner's approval.",
        approvalTier: ApprovalTier.Tier2, requiresApprovalFor: policy => policy == SkimmerOutagePolicy.WakeAll);

    /// <summary><c>skimmer.queue_depth_limit</c>. How many messages may wait for scoring at once.</summary>
    public static readonly SettingKey<int> QueueDepthLimitKey = new(
        "skimmer.queue_depth_limit", 200, SettingScope.Install, SettingRole.Operator,
        "How many messages may wait for scoring at once.", validate: Positive);

    /// <summary><c>skimmer.promotion_min_labels</c>. Labelled decisions needed before the Skimmer may promote messages.</summary>
    public static readonly SettingKey<int> PromotionMinLabelsKey = new(
        "skimmer.promotion_min_labels", 150, SettingScope.Install, SettingRole.Operator,
        "Labelled decisions needed before the Skimmer may promote messages.",
        approvalTier: ApprovalTier.Tier2, validate: NonNegative);

    /// <summary><c>skimmer.promotion_max_miss_bound_bp</c>. Highest miss rate, in basis points, allowed for promotion.</summary>
    public static readonly SettingKey<int> PromotionMaxMissBoundBpKey = new(
        "skimmer.promotion_max_miss_bound_bp", 200, SettingScope.Install, SettingRole.Operator,
        "Highest miss rate, in basis points, allowed for the Skimmer to promote messages.",
        approvalTier: ApprovalTier.Tier2, validate: BasisPoints);

    /// <summary><c>skimmer.digest_quote_mode</c>. How a digest item refers to message text. Encrypted excerpts need doc 14 first.</summary>
    public static readonly SettingKey<DigestQuoteMode> DigestQuoteModeKey = new(
        "skimmer.digest_quote_mode", DigestQuoteMode.Reference, SettingScope.Install, SettingRole.Operator,
        "How a digest item refers to message text: by reference (the default). Encrypted excerpts need doc 14 first.",
        approvalTier: ApprovalTier.Tier2, validate: ImplementedQuoteModes);

    /// <summary><c>skimmer.forced_wake_in_curfew</c>. Whether a forced wake may run during an agent's curfew.</summary>
    public static readonly SettingKey<bool> ForcedWakeInCurfewKey = new(
        "skimmer.forced_wake_in_curfew", false, BazaarSettingScopes.Agent, SettingRole.Operator,
        "Whether a forced wake may run during an agent's curfew.", approvalTier: ApprovalTier.Tier2);

    /// <summary>
    /// <c>skimmer.wake_decisions_retention_days</c>. Age in days after which an unlabelled <c>wake_decisions</c> row may be deleted
    /// (doc 13, "Retention" [PROPOSED]). 0 keeps every row (the default); otherwise at least <see cref="SkimmerRetention.MinDays"/>.
    /// </summary>
    public static readonly SettingKey<int> WakeDecisionsRetentionDaysKey = new(
        "skimmer.wake_decisions_retention_days", 0, SettingScope.Install, SettingRole.Operator,
        "Days to keep unlabelled Skimmer decision rows. 0 keeps them forever (the default); otherwise 30 or more. Labelled decisions stay until their labels go.",
        validate: RetentionDays);

    /// <summary>
    /// <c>skimmer.gate_labels_retention_days</c>. Age in days after which a <c>gate_labels</c> row on an equally old decision may be
    /// deleted (doc 13, "Retention" [PROPOSED]). 0 keeps every row (the default); otherwise at least <see cref="SkimmerRetention.MinDays"/>.
    /// Labels feed the promotion gate, so set this well above the time it takes to reach <c>skimmer.promotion_min_labels</c>.
    /// </summary>
    public static readonly SettingKey<int> GateLabelsRetentionDaysKey = new(
        "skimmer.gate_labels_retention_days", 0, SettingScope.Install, SettingRole.Operator,
        "Days to keep Skimmer gate labels. 0 keeps them forever (the default); otherwise 30 or more. Labels count toward the promotion gate, so keep them long enough to measure.",
        validate: RetentionDays);

    /// <summary>Every <c>skimmer.*</c> key this build reads from the registry.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        ThresholdBpKey, MentionExemptFromScoredCapKey, DmAlwaysWakesKey, ScorerModelKey, ScorerTimeoutMsKey,
        ForcedWakeAfterMinutesKey, OutagePolicyKey, QueueDepthLimitKey, PromotionMinLabelsKey, PromotionMaxMissBoundBpKey,
        DigestQuoteModeKey, ForcedWakeInCurfewKey, WakeDecisionsRetentionDaysKey, GateLabelsRetentionDaysKey,
    ];

    private static string? Positive(int value) => value > 0 ? null : "must be more than 0";

    private static string? NonNegative(int value) => value >= 0 ? null : "must be 0 or more";

    private static string? BasisPoints(int value) => value is >= 0 and <= 10000 ? null : "must be 0 to 10000 basis points";

    private static string? RetentionDays(int value) =>
        value == 0 || value >= SkimmerRetention.MinDays ? null : $"must be 0 (keep forever) or at least {SkimmerRetention.MinDays} days";

    private static string? NonEmpty(string value) => string.IsNullOrWhiteSpace(value) ? "must not be empty" : null;

    private static string? ImplementedQuoteModes(DigestQuoteMode mode) =>
        mode == DigestQuoteMode.EncryptedExcerpt ? "encrypted excerpts are not implemented until doc 14 lands" : null;
}

/// <summary>Limits of the Skimmer's derived-table retention (doc 13, "Retention" [PROPOSED]).</summary>
public static class SkimmerRetention
{
    /// <summary>
    /// The floor in days for a non-zero retention. Shadow measurement needs weeks of labelled decisions, so a setting may keep rows
    /// longer but never shorter than this, and the sweep clamps to it as well.
    /// </summary>
    public const int MinDays = 30;
}


/// <summary>The Skimmer module's contribution to the settings registry (the <c>skimmer.*</c> keys).</summary>
public sealed class SkimmerSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => SkimmerSettings.All;
}
