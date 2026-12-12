using Cdax.Settings;

namespace Bazaar.Server.Analytics;

/// <summary>Who sees per-agent metrics (doc 25 <c>analytics.agent_metrics_visibility</c>).</summary>
public enum AgentMetricsVisibility
{
    Owner,
    OwnerPlusSelf,
    Peers,
}

/// <summary>Project-level morale signals computed from facts, never from agent sentiment (doc 25 Conflicts 2).</summary>
public enum MoraleSignal
{
    BlockedShare,
    ReopenedTasks,
    VoteReversals,
    LoopGuardTrips,
    WardAdmissions,
    QuotaStops,
}

/// <summary>The analytics keys of doc 25. The Analytics module owns them; the host's registry concatenates <see cref="All"/>.</summary>
public static class AnalyticsSettings
{
    public static readonly SettingKey<AgentMetricsVisibility> AgentMetricsVisibilityKey = new(
        "analytics.agent_metrics_visibility", AgentMetricsVisibility.OwnerPlusSelf, SettingScope.Install, SettingRole.Operator,
        "Who may see per-agent metrics: the owner, the owner and the agent itself, or peers. Widening needs approval.",
        ApprovalTier.Tier2, requiresApprovalFor: value => value == AgentMetricsVisibility.Peers);

    public static readonly SettingKey<IReadOnlyList<MoraleSignal>> MoraleSignalsKey = new(
        "analytics.morale_signals", [MoraleSignal.BlockedShare, MoraleSignal.ReopenedTasks, MoraleSignal.VoteReversals, MoraleSignal.LoopGuardTrips],
        SettingScope.Install, SettingRole.Operator,
        "Project-level signals shown as morale. Each is a count or share from recorded facts.");

    public static IReadOnlyList<SettingDefinition> All { get; } = [AgentMetricsVisibilityKey, MoraleSignalsKey];
}
