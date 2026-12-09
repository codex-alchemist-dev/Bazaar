using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ToolHooks;

/// <summary>The tighten-only tool-hook chain (doc 80 section 6.4a, PROPOSED).</summary>
public sealed class ToolHooksComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "tool-hooks",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // Without the dispatcher's hook stage nothing is checked; without settings the shipped defaults apply.
        SoftDependsOn: ["security", "settings", "agent-turns"],
        Provides: ["feature:tool-hooks"],
        Description: "Typed allow, ask, deny and modify hooks around every agent tool call. Lower tiers can only tighten.",
        Tags: ["agents", "security", "tools"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarToolHooks();

        // Doc 80 section 6.8 pattern: named probes, no exception text. Faults are recent hook throws or timeouts, which are denials.
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<IToolHookChain>("toolhooks.chain"),
            ModuleProbe.Of("toolhooks.settings_readable", p => p.GetService<IToolHookConfigSource>() switch
            {
                SettingStoreToolHookConfigSource { LastReadFailed: true } => ProbeOutcome.Broken,
                SettingStoreToolHookConfigSource => ProbeOutcome.Ok,
                _ => ProbeOutcome.NotWired,
            }),
            ModuleProbe.Of("toolhooks.hooks_loaded", p => p.GetService<IToolHookChain>() is ToolHookChain chain && chain.HookCountsByTier.Values.Sum() > 0
                ? ProbeOutcome.Ok
                : ProbeOutcome.NotWired),
            ModuleProbe.Of("toolhooks.hook_faults", p => p.GetService<ToolHookMetrics>()?.FaultedWithin(TimeSpan.FromMinutes(5)) == true
                ? ProbeOutcome.Broken
                : ProbeOutcome.Ok));
    }
}
