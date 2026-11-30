using Bazaar.Server.Modules.Health;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.StatusIncidents.KodoBridge;

/// <summary>
/// The Kodo adapter of the status module (doc 77 section 4.1): Kodo state and incidents to signals and template drafts. Without it
/// (or without Kodo) the status module runs on manual status alone. Optional and off by default.
/// </summary>
public sealed class KodoBridgeComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "status-incidents-kodo-bridge",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["status-incidents", "kodo"],
        Provides: ["feature:status-incidents-kodo-bridge"],
        EnabledByDefault: false,
        Description: "Adapter from Kodo health and incident mode to public status signals and template incident drafts. Kodo detects, the status module publishes.",
        Tags: ["status", "kodo", "adapter"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<KodoStatusBridge>();
        services.TryAddSingleton<IPublicStatusSource>(sp => sp.GetRequiredService<KodoStatusBridge>());
        services.TryAddSingleton<IIncidentSuggestionSource>(sp => sp.GetRequiredService<KodoStatusBridge>());
    }
}
