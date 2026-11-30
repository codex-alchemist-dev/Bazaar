using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Company.Postgres;

/// <summary>
/// The Postgres provider for the Company store as a Bazaar Component. A provider implements a neutral contract and owns no
/// abstractions project of its own, so this class only declares its manifest. The registrations stay in
/// <see cref="CompanyPostgresServiceCollectionExtensions"/>; nothing is registered here yet.
/// </summary>
public sealed class CompanyPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "company-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["company:store:postgres"],
        Description: "Postgres provider for the company feature, storing company records in PostgreSQL.",
        Tags: ["company", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
