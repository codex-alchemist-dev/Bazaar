using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Projects.Postgres;

/// <summary>The projects Postgres provider component manifest. The host composes its stores through its existing extension methods; this class declares the manifest and registers nothing.</summary>
public sealed class ProjectsPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "projects-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // The project store writes its audit rows in the same transaction (ITransactionalAuditLog), so it needs audit.
        DependsOn: ["audit"],
        Provides: ["projects:provider:postgres"],
        Description: "Postgres stores for projects and membership, which the host composes through its extension methods.",
        Tags: ["company", "provider"]);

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
