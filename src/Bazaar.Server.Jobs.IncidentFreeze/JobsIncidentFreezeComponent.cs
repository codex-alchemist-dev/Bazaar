using Bazaar.Server.Kodo.Incidents;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Jobs.IncidentFreeze;

/// <summary>
/// Plugs the job queue into Kodo incident mode (doc 46 section 16.3): registers <see cref="JobIncidentFreeze"/> as a freeze listener and as
/// the poller's claim gate. Without the incident module nothing calls the listener and the gate always allows.
/// </summary>
public sealed class JobsIncidentFreezeComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "jobs-incident-freeze",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["kodo:freeze:jobs"],
        Description: "Holds job claiming while a Kodo incident is open.",
        Tags: ["observability", "safety", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<JobIncidentFreeze>("freeze"));

        // Added once: a second call leaves the first registration.
        if (services.Any(d => d.ServiceType == typeof(JobIncidentFreeze)))
        {
            return;
        }

        services.AddSingleton<JobIncidentFreeze>();
        services.AddSingleton<IKodoFreezeListener>(sp => sp.GetRequiredService<JobIncidentFreeze>());
        services.AddSingleton<IJobClaimGate>(sp => sp.GetRequiredService<JobIncidentFreeze>());
    }
}
