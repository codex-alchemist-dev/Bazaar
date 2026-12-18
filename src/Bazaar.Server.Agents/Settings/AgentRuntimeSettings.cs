using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Settings;
using Cdax.Settings;

namespace Bazaar.Server.Agents.Settings;

/// <summary>How a subagent picks its model (doc 06, <c>runtime.subagent_model_rule</c>). The wire form is the snake_case name.</summary>
public enum SubagentModelRule
{
    /// <summary>The cheapest model the parent's whitelist allows (the default).</summary>
    CheapestAllowed,

    /// <summary>The parent's own model.</summary>
    ParentModel,
}

/// <summary>
/// The <c>runtime.*</c> operator settings from docs/design/06 (settings table). Defaults match the doc. Keys that doc 06 marks as
/// ambiguous or in conflict with another doc are not registered here; they sit in <c>settings-doc-baseline.txt</c> until the owner decides.
/// The limits still come from <see cref="TurnRunnerOptions"/> until these keys are bound (a separate change).
/// </summary>
public static class AgentRuntimeSettings
{
    /// <summary><c>runtime.digest_interval_work_hours</c>. How often the digest runs, in working hours.</summary>
    public static readonly SettingKey<decimal> DigestIntervalWorkHoursKey = new(
        "runtime.digest_interval_work_hours", 2m, SettingScope.Install, SettingRole.Operator,
        "How often an agent's digest runs, in working hours.",
        validate: hours => hours > 0 ? null : "must be more than 0");

    /// <summary><c>runtime.digest_at_shift_start</c>. Whether a digest also runs at the start of a shift.</summary>
    public static readonly SettingKey<bool> DigestAtShiftStartKey = new(
        "runtime.digest_at_shift_start", true, SettingScope.Install, SettingRole.Operator,
        "Whether a digest also runs at the start of each shift.");

    /// <summary><c>runtime.budget.system_tokens</c>. Token budget for the system prompt, per agent.</summary>
    public static readonly SettingKey<int> BudgetSystemTokensKey = new(
        "runtime.budget.system_tokens", 4000, BazaarSettingScopes.Agent, SettingRole.Operator | SettingRole.Owner,
        "Token budget for an agent's system prompt (Haiku-class default).", validate: Positive);

    /// <summary><c>runtime.budget.memory_tokens</c>. Token budget for retrieved memory, per agent.</summary>
    public static readonly SettingKey<int> BudgetMemoryTokensKey = new(
        "runtime.budget.memory_tokens", 4000, BazaarSettingScopes.Agent, SettingRole.Operator | SettingRole.Owner,
        "Token budget for memory an agent receives in a turn.", validate: Positive);

    /// <summary><c>runtime.budget.task_tokens</c>. Token budget for the current task, per agent.</summary>
    public static readonly SettingKey<int> BudgetTaskTokensKey = new(
        "runtime.budget.task_tokens", 2000, BazaarSettingScopes.Agent, SettingRole.Operator | SettingRole.Owner,
        "Token budget for the current task an agent receives in a turn.", validate: Positive);

    /// <summary><c>runtime.budget.vault_tokens</c>. Token budget for Vault content, per agent.</summary>
    public static readonly SettingKey<int> BudgetVaultTokensKey = new(
        "runtime.budget.vault_tokens", 4000, BazaarSettingScopes.Agent, SettingRole.Operator | SettingRole.Owner,
        "Token budget for Vault content an agent receives in a turn.", validate: Positive);

    /// <summary><c>runtime.budget.backread_tokens</c>. Token budget for recent chat history, per agent.</summary>
    public static readonly SettingKey<int> BudgetBackreadTokensKey = new(
        "runtime.budget.backread_tokens", 12000, BazaarSettingScopes.Agent, SettingRole.Operator | SettingRole.Owner,
        "Token budget for the recent chat history an agent reads in a turn.", validate: Positive);

    /// <summary><c>runtime.budget.sonnet_multiplier</c>. Budget multiplier used when a turn runs on a Sonnet-class model.</summary>
    public static readonly SettingKey<decimal> BudgetSonnetMultiplierKey = new(
        "runtime.budget.sonnet_multiplier", 2m, SettingScope.Install, SettingRole.Operator,
        "Budget multiplier for turns that run on a Sonnet-class model.", validate: PositiveDecimal);

    /// <summary><c>runtime.guard.pingpong_limit</c>. Loop guard: back-and-forth exchanges allowed. Raising it needs owner approval.</summary>
    public static readonly SettingKey<int> GuardPingpongLimitKey = new(
        "runtime.guard.pingpong_limit", 6, SettingScope.Install, SettingRole.Operator,
        "Loop guard: back-and-forth exchanges allowed between two agents. Raising it needs the owner's approval.",
        approvalTier: ApprovalTier.Tier2, validate: Positive, requiresApprovalFor: limit => limit > 6);

    /// <summary><c>runtime.guard.mention_depth</c>. Loop guard: how deep a chain of mentions may run. Raising it needs owner approval.</summary>
    public static readonly SettingKey<int> GuardMentionDepthKey = new(
        "runtime.guard.mention_depth", 4, SettingScope.Install, SettingRole.Operator,
        "Loop guard: how deep a chain of mentions may run. Raising it needs the owner's approval.",
        approvalTier: ApprovalTier.Tier2, validate: Positive, requiresApprovalFor: limit => limit > 4);

    /// <summary><c>runtime.guard.wakes_per_hour</c>. Loop guard: wakes an agent may take per hour. Raising it needs owner approval.</summary>
    public static readonly SettingKey<int> GuardWakesPerHourKey = new(
        "runtime.guard.wakes_per_hour", 30, SettingScope.Install, SettingRole.Operator,
        "Loop guard: wakes an agent may take per hour. Raising it needs the owner's approval.",
        approvalTier: ApprovalTier.Tier2, validate: Positive, requiresApprovalFor: limit => limit > 30);

    /// <summary><c>runtime.guard.thread_agent_messages</c>. Loop guard: agent messages allowed in one thread. Raising it needs owner approval.</summary>
    public static readonly SettingKey<int> GuardThreadAgentMessagesKey = new(
        "runtime.guard.thread_agent_messages", 20, SettingScope.Install, SettingRole.Operator,
        "Loop guard: agent messages allowed in one thread. Raising it needs the owner's approval.",
        approvalTier: ApprovalTier.Tier2, validate: Positive, requiresApprovalFor: limit => limit > 20);

    /// <summary><c>runtime.guard.repeat_tool_call</c>. Loop guard: identical tool calls allowed in a row. Raising it needs owner approval.</summary>
    public static readonly SettingKey<int> GuardRepeatToolCallKey = new(
        "runtime.guard.repeat_tool_call", 3, SettingScope.Install, SettingRole.Operator,
        "Loop guard: identical tool calls allowed in a row. Raising it needs the owner's approval.",
        approvalTier: ApprovalTier.Tier2, validate: Positive, requiresApprovalFor: limit => limit > 3);

    /// <summary><c>runtime.turn_step_cap</c>. The most steps one turn may take.</summary>
    public static readonly SettingKey<int> TurnStepCapKey = new(
        "runtime.turn_step_cap", 40, SettingScope.Install, SettingRole.Operator,
        "The most steps one agent turn may take.", validate: Positive);

    /// <summary><c>runtime.harness_profile</c>. The agent's harness profile, set by the owner per agent (doc 06 "Harness profiles", item 2).</summary>
    public static readonly SettingKey<HarnessProfile> HarnessProfileKey = new(
        "runtime.harness_profile", HarnessProfile.Guided, BazaarSettingScopes.Agent, SettingRole.Owner,
        "How much the harness decides for this agent: guided (full prompt and nudges, 10 minutes and 40 steps a turn) or freehand (short prompt, 2 hours and 200 steps a turn, the token quota is the budget).");

    /// <summary><c>runtime.turn_post_max_bytes</c>. The most UTF-8 bytes one turn's final reply may hold; a longer reply is refused.</summary>
    public static readonly SettingKey<int> TurnPostMaxBytesKey = new(
        "runtime.turn_post_max_bytes", 65_536, SettingScope.Install, SettingRole.Operator,
        "The most bytes one agent turn's final reply may hold. A longer reply is refused, not truncated.", validate: Positive);

    /// <summary><c>runtime.subagent_max_depth</c>. How deeply subagents may nest.</summary>
    public static readonly SettingKey<int> SubagentMaxDepthKey = new(
        "runtime.subagent_max_depth", 2, SettingScope.Install, SettingRole.Operator,
        "How deeply subagents may nest.", validate: Positive);

    /// <summary><c>runtime.subagent_max_concurrent</c>. How many subagents may run at once.</summary>
    public static readonly SettingKey<int> SubagentMaxConcurrentKey = new(
        "runtime.subagent_max_concurrent", 3, SettingScope.Install, SettingRole.Operator,
        "How many subagents may run at once.", validate: Positive);

    /// <summary><c>runtime.subagent_step_cap</c>. The most steps one subagent may take.</summary>
    public static readonly SettingKey<int> SubagentStepCapKey = new(
        "runtime.subagent_step_cap", 40, SettingScope.Install, SettingRole.Operator,
        "The most steps one subagent may take.", validate: Positive);

    /// <summary><c>runtime.subagent_may_post</c>. Whether a subagent may post to a GC. Enabling it needs owner approval.</summary>
    public static readonly SettingKey<bool> SubagentMayPostKey = new(
        "runtime.subagent_may_post", false, SettingScope.Install, SettingRole.Operator,
        "Whether a subagent may post to a GC. Enabling it needs the owner's approval.",
        approvalTier: ApprovalTier.Tier2, requiresApprovalFor: enabled => enabled);

    /// <summary><c>runtime.subagent_model_rule</c>. How a subagent picks its model. Always inside the parent's whitelist.</summary>
    public static readonly SettingKey<SubagentModelRule> SubagentModelRuleKey = new(
        "runtime.subagent_model_rule", SubagentModelRule.CheapestAllowed, SettingScope.Install, SettingRole.Operator,
        "How a subagent picks its model: the cheapest allowed model (the default), or the parent's model. Always inside the parent's whitelist.");

    /// <summary><c>runtime.turn_body_retention_days</c>. How long turn bodies are kept. Needs counsel; any change needs owner approval.</summary>
    public static readonly SettingKey<int> TurnBodyRetentionDaysKey = new(
        "runtime.turn_body_retention_days", 90, SettingScope.Install, SettingRole.Operator,
        "How many days turn bodies are kept. Needs counsel review; any change needs the owner's approval.",
        approvalTier: ApprovalTier.Tier2, validate: Positive);

    /// <summary>Every <c>runtime.*</c> key this build reads from the registry.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        DigestIntervalWorkHoursKey, DigestAtShiftStartKey,
        BudgetSystemTokensKey, BudgetMemoryTokensKey, BudgetTaskTokensKey, BudgetVaultTokensKey, BudgetBackreadTokensKey,
        BudgetSonnetMultiplierKey,
        GuardPingpongLimitKey, GuardMentionDepthKey, GuardWakesPerHourKey, GuardThreadAgentMessagesKey, GuardRepeatToolCallKey,
        TurnStepCapKey, TurnPostMaxBytesKey, HarnessProfileKey,
        SubagentMaxDepthKey, SubagentMaxConcurrentKey, SubagentStepCapKey, SubagentMayPostKey, SubagentModelRuleKey,
        TurnBodyRetentionDaysKey,
    ];

    private static string? Positive(int value) => value > 0 ? null : "must be more than 0";

    private static string? PositiveDecimal(decimal value) => value > 0 ? null : "must be more than 0";
}

/// <summary>The Agents module's contribution to the settings registry (the <c>runtime.*</c> keys).</summary>
public sealed class AgentRuntimeSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => AgentRuntimeSettings.All;
}
