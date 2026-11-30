using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Setup.Postgres;

/// <summary>The setup-postgres provider component. It registers no services yet; the feature's services are added here as they land.</summary>
public sealed class SetupPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "setup-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["secrets"],
        Provides: ["setup:provider:postgres"],
        Description: "Postgres provider slot for the server setup feature; registers no services yet.",
        Tags: ["setup", "data", "provider"]);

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
