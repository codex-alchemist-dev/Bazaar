using Bazaar.Server.AgentSafety.AutoContainment;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.KillSwitch;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.AuditAnomaly.KillSwitch;

/// <summary>The kill-switch adapter of the anomaly module (docs/design/48-gap-decisions-security-identity.md section 5.6, host adapters, PROPOSED).</summary>
public sealed class AuditAnomalyKillSwitchComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-anomaly-killswitch",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["audit-anomaly", "agent-safety", "security"],
        Provides: ["audit-anomaly:port:killswitch"],
        EnabledByDefault: false,
        Description: "Engages and lifts anomaly containments through the kill switch, so the kill switch stays the only authority over a stop.",
        Tags: ["audit", "security", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<IAgentStop>("agent-stop"), ModuleProbe.Resolves<KillSwitchEngine>("kill-switch"));
        services.TryAddSingleton<AmbientReleaseRequestSource>();
        services.Replace(ServiceDescriptor.Singleton<IContainmentPort>(sp => new KillSwitchContainmentPort(
            sp.GetRequiredService<IAgentStop>(), sp.GetRequiredService<KillSwitchEngine>(), sp.GetRequiredService<AmbientReleaseRequestSource>())));
    }
}
