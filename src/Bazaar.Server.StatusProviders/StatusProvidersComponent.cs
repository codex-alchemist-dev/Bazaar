using Bazaar.Server.Modules.Health;
using Bazaar.Server.WebAdmin;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Status;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.StatusProviders;

/// <summary>Queue depths and health checks for the admin status page and the status TUI (docs/design/51-web-admin-module.md section 5). No migrations of its own.</summary>
public sealed class StatusProvidersComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "status-providers",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:status-providers"],
        Description: "Queue depths and health checks reported to the admin status page and the status TUI.",
        Tags: ["observability", "infrastructure"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarStatusProviders();
    }
}

public static class StatusProvidersRegistration
{
    public static IServiceCollection AddBazaarStatusProviders(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IAdminQueueDepthSource>(sp => new AgentQueueDepthSource(sp.GetRequiredService<IStatusFactsSource>()));
        services.AddSingleton<IAdminHealthSource>(sp => new CoreHealthSource(sp.GetRequiredService<IStatusFactsSource>()));
        return services;
    }
}
