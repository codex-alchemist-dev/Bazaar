using Bazaar.Server.Dashboard;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Alerts.Http;

/// <summary>
/// The client-facing adapter of the Alert module (docs/design/96 section 7, WP-A6): the list and act routes, and the start-screen
/// "Open alerts" section. The routes are mapped by the host. Without the Dashboard module the section source is never read; without the
/// Alert module this adapter is not loaded and the routes answer 404, which is how a client knows to leave the pane out.
/// </summary>
public sealed class AlertsHttpComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "alerts-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["alerts"],
        SoftDependsOn: ["dashboard"],
        Provides: ["feature:alerts-http", "dashboard:section:alerts"],
        Description: "HTTP adapter for the alert module: list, acknowledge, snooze and resolve routes, and the open-alerts dashboard section.",
        Tags: ["alerts", "wire"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, AlertsHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // The alert store is the Postgres provider's; without it the section reads as empty.
        services.AddSingleton<IDashboardSectionSource>(sp => new AlertDashboardSource(sp.GetService<IAlertStore>(), sp.GetRequiredService<AlertTierRegistry>()));
    }
}
