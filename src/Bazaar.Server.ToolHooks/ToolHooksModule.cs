using Bazaar.Server.Security.Policy;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.ToolHooks;

/// <summary>Composition for the tool-hook chain (doc 80 section 6.4a).</summary>
public static class ToolHooksModule
{
    /// <summary>
    /// Registers the chain, its counters and the settings contribution. Parts that may be missing (the settings store, the capability
    /// registry, agent sources) are looked up when used, so a host without them still starts: the chain then uses the shipped defaults.
    /// </summary>
    public static IServiceCollection AddBazaarToolHooks(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ToolHookMetrics>();
        services.AddSingleton<ISettingContribution, ToolHookSettingContribution>();
        services.TryAddSingleton<IToolHookConfigSource>(sp =>
            sp.GetService<ISettingStore>() is { } store
                ? new SettingStoreToolHookConfigSource(store, sp.GetService<ILogger<SettingStoreToolHookConfigSource>>())
                : new StaticToolHookConfigSource(ToolHookConfig.Default));
        services.TryAddSingleton<IToolHookChain>(sp => new ToolHookChain(
            sp.GetServices<IPreToolHook>(),
            sp.GetServices<IPostToolHook>(),
            sp.GetRequiredService<IToolHookConfigSource>(),
            sp.GetRequiredService<ToolHookMetrics>(),
            () => sp.GetService<CapabilityRegistry>(),
            sp.GetServices<IAgentToolHookSource>(),
            sp.GetServices<HookRequirement>(),
            sp.GetService<ILogger<ToolHookChain>>()));
        return services;
    }
}
