using Bazaar.Server.Modules.Health;
using Bazaar.Server.Support.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Support.GcBridge;

/// <summary>
/// The optional GC mirror of support tickets (doc 77 sections 4 and 9.6): ticket events appear in one chosen GC as <c>system</c> events
/// with the ticket id and subject only. It adds an <see cref="ISupportEventSink"/> and one settings row. Off by default.
/// </summary>
public sealed class GcBridgeComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "support-gc-bridge",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["support", "gc"],
        Provides: ["feature:support-gc-bridge"],
        EnabledByDefault: false,
        Description: "Mirrors support ticket events (opened, assigned, resolved) into a chosen GC as system events carrying the ticket id and subject only.",
        Tags: ["support", "gc", "adapter"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, GcBridgeSettingContribution>());
        services.TryAddSingleton<IGcBridgeTarget, SettingsGcBridgeTarget>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISupportEventSink, GcBridgeEventSink>());
    }

    private sealed class GcBridgeSettingContribution : ISettingContribution
    {
        public IReadOnlyList<SettingDefinition> Settings { get; } = [GcBridgeSettings.GcId];
    }
}
