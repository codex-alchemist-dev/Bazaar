using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Constellation.Http;

/// <summary>The constellation HTTP provider component manifest. The host maps its routes through its existing endpoint methods; this class declares the manifest and registers nothing.</summary>
public sealed class ConstellationHttpComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "constellation-http",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["constellation"],
        Provides: ["constellation:provider:http"],
        Description: "HTTP provider for the Constellation knowledge graph. The host maps its routes through the existing endpoint methods.",
        Tags: ["constellation", "wire", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, ConstellationHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
