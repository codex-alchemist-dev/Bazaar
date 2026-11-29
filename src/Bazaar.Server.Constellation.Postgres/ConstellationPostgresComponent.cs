using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Constellation.Postgres;

/// <summary>
/// The Postgres provider for the Constellation store, with its embedded SQL and the in-memory variant. Declares identity only;
/// the host composition (Bazaar.Server.Host) registers its services.
/// </summary>
public sealed class ConstellationPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "constellation-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:constellation-postgres"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        // Intentionally empty: the host composition registers this project's services.
    }
}
