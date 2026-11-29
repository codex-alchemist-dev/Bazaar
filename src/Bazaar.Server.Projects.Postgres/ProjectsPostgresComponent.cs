using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Projects.Postgres;

/// <summary>
/// The Postgres provider for the projects store and project membership. Declares identity only; the host composition
/// (Bazaar.Server.Host) registers its services.
/// </summary>
public sealed class ProjectsPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "projects-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:projects-postgres"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        // Intentionally empty: the host composition registers this project's services.
    }
}
