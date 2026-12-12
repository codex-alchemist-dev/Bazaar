using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Dashboard.BuildUsage;

/// <summary>Adds the "Build health" and "Usage today" sections to the start-screen dashboard (docs/design/02 and 28). A missing Health or Observatory module leaves its section out.</summary>
public sealed class BuildUsageComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "dashboard-build-usage",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["dashboard", "health", "observatory"],
        Provides: ["dashboard:section:build-health", "dashboard:section:usage-today"],
        Description: "Adds the build health and usage-today sections to the start-screen dashboard.",
        Tags: ["dashboard", "health", "usage"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IDashboardSectionSource, BuildHealthSource>();
        services.AddSingleton<IDashboardSectionSource, UsageTodaySource>();
    }
}
