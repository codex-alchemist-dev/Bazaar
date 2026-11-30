using Cdax.Core;
using System.Text.Json;
using Bazaar.Server.Agents.Settings;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Settings;

/// <summary>The <c>runtime.*</c> keys from doc 06: defaults, scope, approval and registration (database-free).</summary>
public sealed class AgentRuntimeSettingsTests
{
    private static readonly SettingActor _operator = new(Principal.User("operator"), SettingRole.Operator);

    /// <summary>Outcome of a write of <paramref name="value"/> by an operator, in wire form.</summary>
    private static SettingWriteOutcome Outcome<T>(SettingKey<T> key, T value) =>
        key.Evaluate(_operator, JsonSerializer.SerializeToElement(value, SettingJson.Options)).Outcome;

    [Fact]
    public void Loop_guard_defaults_match_doc_06()
    {
        Assert.Equal(6, AgentRuntimeSettings.GuardPingpongLimitKey.Default);
        Assert.Equal(4, AgentRuntimeSettings.GuardMentionDepthKey.Default);
        Assert.Equal(30, AgentRuntimeSettings.GuardWakesPerHourKey.Default);
        Assert.Equal(20, AgentRuntimeSettings.GuardThreadAgentMessagesKey.Default);
        Assert.Equal(3, AgentRuntimeSettings.GuardRepeatToolCallKey.Default);
    }

    [Fact]
    public void Budgets_are_per_agent_and_default_to_doc_06_values()
    {
        Assert.Equal(BazaarSettingScopes.Agent, AgentRuntimeSettings.BudgetSystemTokensKey.Scope);
        Assert.Equal(4000, AgentRuntimeSettings.BudgetSystemTokensKey.Default);
        Assert.Equal(2000, AgentRuntimeSettings.BudgetTaskTokensKey.Default);
        Assert.Equal(12000, AgentRuntimeSettings.BudgetBackreadTokensKey.Default);
        Assert.Equal(2m, AgentRuntimeSettings.BudgetSonnetMultiplierKey.Default);
    }

    [Fact]
    public void Raising_a_loop_guard_limit_needs_owner_approval_but_lowering_it_does_not()
    {
        var key = AgentRuntimeSettings.GuardWakesPerHourKey;

        Assert.Equal(SettingWriteOutcome.PendingApproval, Outcome(key, 60));
        Assert.Equal(SettingWriteOutcome.Accepted, Outcome(key, 10));
    }

    [Fact]
    public void Enabling_subagent_posting_needs_owner_approval()
    {
        Assert.Equal(SettingWriteOutcome.PendingApproval, Outcome(AgentRuntimeSettings.SubagentMayPostKey, true));
        Assert.Equal(SettingWriteOutcome.Accepted, Outcome(AgentRuntimeSettings.SubagentMayPostKey, false));
    }

    [Fact]
    public void Subagent_model_rule_uses_the_doc_wire_names()
    {
        Assert.Equal("\"cheapest_allowed\"", AgentRuntimeSettings.SubagentModelRuleKey.DefaultValueJson);
        Assert.Equal(SubagentModelRule.CheapestAllowed, AgentRuntimeSettings.SubagentModelRuleKey.Default);
    }

    [Fact]
    public void A_zero_or_negative_budget_is_refused()
    {
        Assert.Equal(SettingWriteOutcome.Rejected, Outcome(AgentRuntimeSettings.BudgetSystemTokensKey, 0));
        Assert.Equal(SettingWriteOutcome.Rejected, Outcome(AgentRuntimeSettings.TurnStepCapKey, -1));
    }

    [Fact]
    public void The_contribution_is_registered_with_the_built_in_keys()
    {
        var registry = BuiltInSettingRegistries.WithContributions([new AgentRuntimeSettingContribution()]);

        foreach (var key in AgentRuntimeSettings.All)
        {
            Assert.True(registry.Contains(key), key.Name);
        }
    }
}
