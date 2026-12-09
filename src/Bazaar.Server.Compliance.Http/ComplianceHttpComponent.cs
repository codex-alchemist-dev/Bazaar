using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Compliance.Http;

/// <summary>The HTTP provider of the compliance module: registers the owner-only routes. It adds no services besides the route table.</summary>
public sealed class ComplianceHttpComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "compliance-http",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["compliance"],
        Provides: ["compliance:provider:http"],
        Description: "Owner-only HTTP routes for data-subject requests and generated compliance reports.",
        Tags: ["privacy", "wire", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, ComplianceHttpEndpoints>();
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
