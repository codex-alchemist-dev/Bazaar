using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Jobs.Postgres;

/// <summary>
/// The Postgres provider of the job queue (doc 82). It supplies the store behind the Jobs module's <c>IJobStore</c> port; the host
/// composes it through <see cref="JobsPostgresServiceCollectionExtensions.AddBazaarJobsPostgres"/>. The provider registers no
/// service of its own beyond that.
/// </summary>
public sealed class JobsPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "jobs-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:jobs-postgres"],
        Description: "Postgres provider of the job queue store, composed by the host alongside the shared PostgreSQL data source.",
        Tags: ["jobs", "data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}
