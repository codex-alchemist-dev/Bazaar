using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingStore.Postgres;

/// <summary>
/// The Postgres provider for the coding stores: check-run and tool-call persistence. Declares identity only; the host composition (Bazaar.Server.Host) registers its services.
/// </summary>
public sealed class CodingStorePostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-store-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:coding-store-postgres"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        // Intentionally empty: the host composition registers this project's services.
    }
}
