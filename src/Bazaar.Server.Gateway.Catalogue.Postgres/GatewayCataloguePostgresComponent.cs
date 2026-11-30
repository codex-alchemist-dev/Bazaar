using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Gateway.Catalogue.Postgres;

/// <summary>The gateway-catalogue-postgres component (Provider). It registers no services yet; the feature's services are added here as they land.</summary>
public sealed class GatewayCataloguePostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gateway-catalogue-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["gateway"],
        Provides: ["gateway:provider:catalogue-postgres"],
        Description: "Postgres provider that stores the model gateway catalogue.",
        Tags: ["ai-gateway", "provider", "data"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
