using Bazaar.Server.Security.Policy;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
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

    // ---- Kodo health (doc 80 section 6.8 pattern)

    private static async Task<HealthResult> ReadinessAsync(IServiceProvider sp) =>
        await sp.GetServices<IModuleHealth>().Single(h => h.ModuleId == "tool-hooks").ReadinessAsync(CancellationToken.None);

    [Fact]
    public async Task Health_warns_when_no_hook_is_loaded_passes_when_one_is_and_fails_after_a_fresh_hook_fault()
    {
        var services = new ServiceCollection();
        new ToolHooksComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var bare = services.BuildServiceProvider();
        var warn = await ReadinessAsync(bare);
        Assert.Equal(HealthStatus.Warn, warn.Status);
        Assert.Contains("toolhooks.hooks_loaded", warn.Reason);

        var withHook = new ServiceCollection();
        new ToolHooksComponent().AddServices(withHook, new ConfigurationBuilder().Build());
        var thrower = new FuncPreHook("bad", HookTier.Platform, _ => throw new InvalidOperationException());
        withHook.AddSingleton<IPreToolHook>(thrower);
        await using var sp = withHook.BuildServiceProvider();
        // No settings store: the settings probe is not wired, so the roll-up stays at warn until a fault makes it fail.
        Assert.Equal(HealthStatus.Warn, (await ReadinessAsync(sp)).Status);

        await sp.GetRequiredService<IToolHookChain>().EvaluateCallAsync(T.Call(), CancellationToken.None);
        var fail = await ReadinessAsync(sp);
        Assert.Equal(HealthStatus.Fail, fail.Status);
        Assert.Contains("toolhooks.hook_faults", fail.Reason);
        Assert.DoesNotContain("InvalidOperation", fail.Reason);
    }

    [Fact]
    public async Task Faults_are_counted_apart_from_ordinary_denials()
    {
        var chain = T.Chain([new FuncPreHook("deny", HookTier.Platform, _ => ValueTask.FromResult(HookDecision.Deny("no")))]);
        await chain.EvaluateCallAsync(T.Call(), CancellationToken.None);
        Assert.Equal(0, chain.Metrics.Faults);
        Assert.False(chain.Metrics.FaultedWithin(TimeSpan.FromMinutes(5)));

        var bad = T.Chain([new FuncPreHook("bad", HookTier.Platform, _ => ValueTask.FromResult<HookDecision>(null!))]);
        await bad.EvaluateCallAsync(T.Call(), CancellationToken.None);
        Assert.Equal(1, bad.Metrics.Faults);
        Assert.True(bad.Metrics.FaultedWithin(TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void The_approval_note_is_plain_capped_and_has_no_control_characters()
    {
        var outcome = new HookCallOutcome(HookVerdict.Ask, "line1\nline2\u0007" + new string('x', 1000), "h", HookTier.Agent);
        var note = HookApprovalNote.For(outcome);
        Assert.True(note.Length <= HookApprovalNote.MaxLength);
        Assert.DoesNotContain('\n', note);
        Assert.StartsWith("Tool hook 'h' (agent tier) asks for your approval: line1line2", note);
    }
}
