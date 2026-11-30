using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Dashboard.Gc;

/// <summary>Provider part of the dashboard: registers the "Unread and mentions" section over the GC catch-up reader (registered by <c>AddBazaarGcPostgres</c>).</summary>
public sealed class DashboardGcComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "dashboard-gc",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["gc"],
        Provides: ["dashboard:section:unread-mentions"],
        Description: "Adds the unread GCs and mentions section to the start-screen dashboard.",
        Tags: ["dashboard", "gc"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IGcCatchUpProvider, PostgresGcCatchUpProvider>();
        services.AddSingleton<IDashboardSectionSource, GcUnreadSource>();
    }
}
