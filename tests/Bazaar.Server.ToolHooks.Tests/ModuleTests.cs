using Bazaar.Server.Security.Policy;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ToolHooks.Tests;

public class ModuleTests
{
    [Fact]
    public async Task Without_a_settings_store_or_capability_registry_the_chain_still_resolves_and_uses_the_defaults()
    {
        var services = new ServiceCollection().AddBazaarToolHooks();
        await using var sp = services.BuildServiceProvider();
        var chain = sp.GetRequiredService<IToolHookChain>();
        Assert.Equal(HookVerdict.Allow, (await chain.EvaluateCallAsync(T.Call(), CancellationToken.None)).Verdict);
    }

    [Fact]
    public void A_missing_required_hook_fails_when_the_chain_is_resolved()
    {
        var services = new ServiceCollection().AddBazaarToolHooks();
        services.AddSingleton(new HookRequirement("must.exist", HookTier.Platform));
        using var sp = services.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<IToolHookChain>());
    }

    [Fact]
    public async Task Registered_hooks_are_picked_up_from_the_container()
    {
        var services = new ServiceCollection().AddBazaarToolHooks();
        services.AddSingleton<IPreToolHook>(new FuncPreHook("x", HookTier.Platform, _ => ValueTask.FromResult(HookDecision.Deny("blocked"))));
        await using var sp = services.BuildServiceProvider();
        Assert.Equal(HookVerdict.Deny, (await sp.GetRequiredService<IToolHookChain>().EvaluateCallAsync(T.Call(), CancellationToken.None)).Verdict);
    }

    [Fact]
    public void The_component_manifest_is_a_feature_with_no_hard_dependencies()
    {
        var m = ToolHooksComponent.ManifestDefinition;
        Assert.Empty(m.DependsOn);
        Assert.Contains("feature:tool-hooks", m.Provides);
    }

    [Theory]
    [InlineData("normal", true)]
    [InlineData("plan", true)]
    [InlineData("ask-all", true)]
    [InlineData("bypass", false)]
    [InlineData("auto", false)]
    [InlineData("", false)]
    public void The_mode_setting_accepts_three_values_and_nothing_like_a_bypass(string value, bool valid) =>
        Assert.Equal(valid, ToolHookSettings.ParseMode(value) is not null);

    [Fact]
    public void The_mode_enum_has_no_value_that_skips_approval() =>
        Assert.Equal(["Normal", "Plan", "AskAll"], Enum.GetNames<ToolHookMode>());

    [Fact]
    public void Settings_are_install_scope_and_the_mode_and_rules_need_owner_approval()
    {
        Assert.Equal(3, ToolHookSettings.All.Count);
        Assert.Equal(ApprovalTier.Tier2, ToolHookSettings.Mode.ApprovalTier);
        Assert.Equal(ApprovalTier.Tier2, ToolHookSettings.Rules.ApprovalTier);
        Assert.Equal(ApprovalTier.None, ToolHookSettings.HookTimeoutMs.ApprovalTier);
        Assert.Equal(2000, ToolHookSettings.HookTimeoutMs.Default);
    }

    [Fact]
    public void Chain_reports_hook_counts_per_tier()
    {
        var chain = T.Chain(
            [new FuncPreHook("a", HookTier.Platform, _ => ValueTask.FromResult(HookDecision.Allowed)), new FuncPreHook("b", HookTier.Agent, _ => ValueTask.FromResult(HookDecision.Allowed))],
            [new FuncPostHook("c", HookTier.Platform, _ => ValueTask.FromResult(HookDecision.Allowed))]);
        Assert.Equal(2, chain.HookCountsByTier[HookTier.Platform]);
        Assert.Equal(0, chain.HookCountsByTier[HookTier.Company]);
        Assert.Equal(1, chain.HookCountsByTier[HookTier.Agent]);
    }
}
