using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditAnomaly.Http;

/// <summary>HTTP route for undoing an anomaly containment with the owner's signed approval (doc 29, Containment undo).</summary>
public sealed class AuditAnomalyHttpComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-anomaly-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["audit-anomaly"],
        SoftDependsOn: ["audit-anomaly-biometric", "audit-anomaly-killswitch", "approvals"],
        Provides: ["feature:audit-anomaly-http"],
        EnabledByDefault: false,
        Description: "Route that undoes an anomaly containment when the owner's device signs and presents a biometric assertion.",
        Tags: ["audit", "wire", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, AuditAnomalyHttpEndpoints>();
    }
}
