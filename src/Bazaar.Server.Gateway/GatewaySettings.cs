using Bazaar.Server.Gateway.Policy;
using Cdax.Settings;

namespace Bazaar.Server.Gateway;

/// <summary>
/// The <c>gateway.*</c> settings from doc 05 ("Settings"), all install scope and operator-changed. Defaults follow the table.
/// Keys marked "needs counsel" keep their protective default; a change that lowers one needs owner approval (Tier 2).
/// Floors live in the validators, so they hold for every write path.
/// </summary>
public static class GatewaySettings
{
    public static readonly SettingKey<DelegatedRouteMapping> DelegatedRouteMappingKey = new(
        "gateway.delegated_route.mapping", DelegatedRouteMapping.OneRoutePerProfile, SettingScope.Install, SettingRole.Operator,
        "Delegated routes: one route per profile, or one route shared by all profiles.");

    public static readonly SettingKey<ClaudeOrder> ClaudeOrderKey = new(
        "gateway.claude.order", ClaudeOrder.NativeFirst, SettingScope.Install, SettingRole.Operator,
        "Claude lane: try the owner's native API key first, or the pooled free source first.");

    public static readonly SettingKey<bool> ClaudePooledWhenNoNativeKey = new(
        "gateway.claude.pooled_when_no_native_key", true, SettingScope.Install, SettingRole.Operator,
        "Claude lane: use the pooled source when no native API key is configured.");

    public static readonly SettingKey<GeminiOrder> GeminiOrderKey = new(
        "gateway.gemini.order", GeminiOrder.PaidFirst, SettingScope.Install, SettingRole.Operator,
        "Gemini: try paid keys first, or free keys first.");

    public static readonly SettingKey<bool> OutboundProxyUi = new(
        "gateway.outbound_proxy.ui", false, SettingScope.Install, SettingRole.Operator,
        "Show the outbound proxy settings in the setup wizard and advanced settings.");

    public static readonly SettingKey<bool> MultiKeyUi = new(
        "gateway.multi_key.ui", false, SettingScope.Install, SettingRole.Operator,
        "Show the multiple-keys-per-provider settings in the setup wizard and advanced settings.");

    // TODO(component): doc 05 says this flag is per provider. The registry has no per-provider key shape yet; this is one
    // install-wide bool until the component model (PR #125, not merged) defines provider components.
    public static readonly SettingKey<bool> MultiAccountEnabled = new(
        "gateway.multi_account.enabled", false, SettingScope.Install, SettingRole.Operator,
        "Allow multi-account use. Needs counsel and provider-terms review before enabling; enabling needs owner approval (Tier 2).",
        approvalTier: ApprovalTier.Tier2,
        requiresApprovalFor: enabled => enabled);

    public static readonly SettingKey<FreeTierAckMode> FreeTierAckModeKey = new(
        "gateway.free_tier.ack_mode", FreeTierAckMode.Required, SettingScope.Install, SettingRole.Operator,
        "Free-tier data terms: required acknowledgement, or recorded (needs counsel). Recording needs owner approval (Tier 2).",
        approvalTier: ApprovalTier.Tier2,
        requiresApprovalFor: mode => mode == FreeTierAckMode.Recorded);

    public static readonly SettingKey<int> CatalogueRefreshHours = new(
        "gateway.catalogue.refresh_hours", 0, SettingScope.Install, SettingRole.Operator,
        "Hours between automatic catalogue refreshes. 0 means only release updates and the manual check.",
        validate: AtLeast(0));

    public static readonly SettingKey<int> LongPromptWarnTokens = new(
        "gateway.long_prompt.warn_tokens", 100000, SettingScope.Install, SettingRole.Operator,
        "Prompt size in tokens above which the gateway emits a warning event.",
        validate: AtLeast(1));

    public static readonly SettingKey<int> LongPromptHardCapTokens = new(
        "gateway.long_prompt.hard_cap_tokens", 0, SettingScope.Install, SettingRole.Operator,
        "Prompt size in tokens above which a call is refused. 0 means off.",
        validate: AtLeast(0));

    public static readonly SettingKey<bool> FreeLlmApiWarnOnVersionChange = new(
        "gateway.freellmapi.warn_on_version_change", true, SettingScope.Install, SettingRole.Operator,
        "Warn when the FreeLLMAPI version changes.");

    public static readonly SettingKey<int> UsageRetentionDays = new(
        "gateway.usage.retention_days", 0, SettingScope.Install, SettingRole.Operator,
        "Days of usage records kept. 0 means indefinite (needs counsel). Setting a non-zero value needs owner approval (Tier 2).",
        approvalTier: ApprovalTier.Tier2,
        validate: AtLeast(0),
        requiresApprovalFor: days => days != 0);

    public static readonly SettingKey<int> FirstEventTimeoutSeconds = new(
        "gateway.first_event_timeout_seconds", 120, SettingScope.Install, SettingRole.Operator,
        "Seconds one model attempt may take to produce its first event before it fails with a retryable timeout. 1 to 3600.",
        validate: Between(1, 3600));

    public static readonly SettingKey<int> IdleTimeoutSeconds = new(
        "gateway.idle_timeout_seconds", 60, SettingScope.Install, SettingRole.Operator,
        "Seconds a model stream may stay silent between events before the attempt fails with a retryable timeout. 1 to 3600.",
        validate: Between(1, 3600));

    public static readonly SettingKey<string> EmbeddingRoute = new(
        "gateway.embedding.route", "", SettingScope.Install, SettingRole.Operator,
        "The model id or route name the install's embeddings use when a caller names none. Empty means unset; embedding calls then fail with embedding_route_unset.",
        validate: ValidEmbeddingRoute);

    /// <summary>
    /// The routing preset new agents start from (doc 45 step 9, <c>models.defaultPreset</c>). A name only: the preset's members come
    /// from the sources the operator configured. The shipped default is the free lane (doc 45), the safest because it spends nothing.
    /// </summary>
    public static readonly SettingKey<string> DefaultPreset = new(
        "gateway.default_preset", "free-lane", SettingScope.Install, SettingRole.Operator,
        "Name of the default routing preset: a lower-case slug such as free-lane.",
        validate: CheckPresetName);

    /// <summary>
    /// True once the operator has acknowledged, in the setup wizard or the admin panel, that some free tiers train on prompts
    /// (doc 05, "FreeLLMAPI guided setup" step 2; CLAUDE.md). The value and its timestamp are audited by the settings store.
    /// Free-tier sources are not accepted by the wizard while this is false. It holds no secret.
    /// </summary>
    public static readonly SettingKey<bool> FreeTierTrainingAcknowledged = new(
        "gateway.free_tier.training_acknowledged", false, SettingScope.Install, SettingRole.Operator,
        "The operator has acknowledged that some free tiers train on prompts. Free-tier sources need it.");

    /// <summary>
    /// The FreeLLMAPI models the shipped <c>custom/*</c> route may serve, as provider-qualified ids. Empty means the whitelists of the
    /// default roster presets that use a delegated route (Charles and the juniors, doc 07) are used. The list is a safe shipped
    /// default, not an owner decision (doc 05b open question 1): the operator edits it, and an <c>auto</c> entry or wildcard is refused.
    /// </summary>
    public static readonly SettingKey<IReadOnlyList<string>> DelegatedRouteDefaultWhitelist = new(
        "gateway.delegated_route.default_whitelist", [], SettingScope.Install, SettingRole.Operator,
        "Provider-qualified models the default custom/* route may serve. Empty uses the default roster's whitelists. No auto entry, no wildcard.",
        validate: CheckDelegatedWhitelist);

    /// <summary>Every gateway key, in doc 05 table order.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        DelegatedRouteMappingKey,
        ClaudeOrderKey,
        ClaudePooledWhenNoNativeKey,
        GeminiOrderKey,
        OutboundProxyUi,
        MultiKeyUi,
        FreeTierAckModeKey,
        MultiAccountEnabled,
        CatalogueRefreshHours,
        LongPromptWarnTokens,
        LongPromptHardCapTokens,
        FreeLlmApiWarnOnVersionChange,
        UsageRetentionDays,
        FirstEventTimeoutSeconds,
        IdleTimeoutSeconds,
        EmbeddingRoute,
        DefaultPreset,
        FreeTierTrainingAcknowledged,
        DelegatedRouteDefaultWhitelist,
    ];

    // Empty is the safe default (unset). Anything else must be a model id or a route name; wildcards and auto routes never resolve.
    private static string? ValidEmbeddingRoute(string value) =>
        value.Length == 0 || ModelRef.TryParse(value, out _) || RouteNames.IsValid(value)
            ? null
            : "must be empty, a provider-qualified model id, or a route name (no wildcard, no auto).";

    private static string? CheckDelegatedWhitelist(IReadOnlyList<string> entries)
    {
        foreach (var entry in entries)
        {
            if (!ModelRef.TryParse(entry, out var model) || model.ModelId.StartsWith("auto", StringComparison.OrdinalIgnoreCase) || model.ModelId.Contains('*', StringComparison.Ordinal))
                return "each entry must be a provider-qualified model id (provider:model), with no auto entry and no wildcard.";
        }

        return null;
    }

    private static string? CheckPresetName(string name)
    {
        if (name.Length is 0 or > 63 || !char.IsAsciiLetterOrDigit(name[0]) || name.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')))
            return "must be a lower-case slug: letters, digits and dashes, up to 63 characters.";
        return null;
    }

    private static Func<int, string?> Between(int min, int max) =>
        value => value >= min && value <= max ? null : $"must be {min} to {max}; got {value}.";

    private static Func<int, string?> AtLeast(int min) =>
        value => value >= min ? null : $"must be at least {min}; got {value}.";
}
