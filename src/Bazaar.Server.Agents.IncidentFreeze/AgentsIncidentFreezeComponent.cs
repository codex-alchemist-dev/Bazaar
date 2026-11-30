using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Kodo.Incidents;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Agents.IncidentFreeze;

/// <summary>
/// Plugs the agents into Kodo incident mode (doc 46 section 16.3): registers <see cref="AgentIncidentFreeze"/> as a freeze listener and as a
/// wake gate. Without the incident module nothing calls the listener and the gate always allows; without the agents nothing asks the gate.
/// </summary>
public sealed class AgentsIncidentFreezeComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "agents-incident-freeze",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["kodo:freeze:agents"],
        Description: "Holds agent wakes while a Kodo incident is open.",
        Tags: ["observability", "safety", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<AgentIncidentFreeze>("freeze"));
        // Added once: a second call leaves the first registration (a factory cannot be told apart by TryAddEnumerable).
        if (services.Any(d => d.ServiceType == typeof(AgentIncidentFreeze)))
        {
            return;
        }

        services.AddSingleton<AgentIncidentFreeze>();
        services.AddSingleton<IKodoFreezeListener>(sp => sp.GetRequiredService<AgentIncidentFreeze>());
        services.AddSingleton<IAsyncAgentWakeGate>(sp => sp.GetRequiredService<AgentIncidentFreeze>());
    }
}
