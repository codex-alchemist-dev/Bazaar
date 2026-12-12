using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Dashboard.WorkLoop;

/// <summary>Adds the "Work loop" section to the start-screen dashboard (docs/design/02, Since-last-seen dashboard [PROPOSED]). Without a reader provider the section is left out.</summary>
public sealed class WorkLoopComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "dashboard-work-loop",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["dashboard"],
        Provides: ["dashboard:section:work-loop"],
        Description: "Adds the work-loop section (who is on shift, resting, on vacation or called in; stalled and revived cards; planning rounds; handover notes) to the start-screen dashboard.",
        Tags: ["dashboard"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IDashboardSectionSource, WorkLoopSource>();
    }
}
