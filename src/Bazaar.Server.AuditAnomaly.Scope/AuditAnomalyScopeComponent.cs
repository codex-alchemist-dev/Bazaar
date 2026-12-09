using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.AuditAnomaly.Scope;

/// <summary>Binds the agent scope provider from <c>Bazaar:AuditAnomaly:Scope</c> (doc 48 section 5.6, PROPOSED).</summary>
public sealed class AuditAnomalyScopeComponent : ICdaxModule
{
    public const string Section = "Bazaar:AuditAnomaly:Scope";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-anomaly-scope",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["audit-anomaly"],
        Provides: ["audit-anomaly:port:agent-scope"],
        EnabledByDefault: false,
        Description: "Tells the anomaly rules which object types an agent may read, from an operator list. No list means every read is in scope.",
        Tags: ["audit", "security", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        var section = configuration.GetSection(Section);
        var allowed = ConfiguredAgentScopeProvider.Parse(section["AllowedObjectTypes"]);
        var own = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var child in section.GetSection("Principals").GetChildren())
            own[child.Key] = ConfiguredAgentScopeProvider.Parse(child.Value);
        services.Replace(ServiceDescriptor.Singleton<IAgentScopeProvider>(new ConfiguredAgentScopeProvider(allowed, own)));
    }
}
