using Bazaar.Server.Compliance;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gateway.Compliance;

/// <summary>
/// Adapter that gives the compliance reports their processor list (doc 48 section 12) from the registered gateway adapters. It replaces the
/// compliance module's empty "not configured" default, whichever of the two modules is composed first.
/// </summary>
public sealed class GatewayComplianceComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gateway-compliance",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["compliance"],
        Provides: ["compliance:source:processors"],
        Description: "Lists the model providers that receive data (from the registered gateway adapters) for compliance reports.",
        Tags: ["privacy", "compliance", "ai-gateway", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.Replace(ServiceDescriptor.Singleton<IProcessorRegistry, GatewayProcessorRegistry>());
    }
}
