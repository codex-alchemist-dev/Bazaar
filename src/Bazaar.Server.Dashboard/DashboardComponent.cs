using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Dashboard;

/// <summary>
/// The start-screen dashboard module (docs/design/28 Start screen, 27 section order). It assembles the registered
/// <see cref="IDashboardSectionSource"/>s into one "since last seen" answer. It owns no data: every figure comes from a source that
/// the owning feature module registers.
/// </summary>
public sealed class DashboardComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "dashboard",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["dashboard:since-last-seen"],
        Description: "Assembles the start-screen since-last-seen dashboard from pluggable section sources.",
        Tags: ["dashboard", "client-feed"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, DashboardEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<DashboardAssembler>();
    }
}
