using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Compliance.Postgres;

/// <summary>
/// The Postgres provider of the compliance module: binds <see cref="IDsrStore"/> to <c>dsr_request</c>. It needs the shared
/// <c>NpgsqlDataSource</c> in the container, supplied by the host. The migration is the embedded <c>Sql/compliance</c> folder; the host's
/// migration list reads it.
/// </summary>
public sealed class CompliancePostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "compliance-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["compliance"],
        Provides: ["provider:compliance-postgres"],
        Description: "Postgres provider for the compliance module, storing data-subject requests.",
        Tags: ["privacy", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<IDsrStore, PostgresDsrStore>();
    }
}
