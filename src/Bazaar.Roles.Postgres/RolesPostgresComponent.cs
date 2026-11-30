using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Roles.Postgres;

/// <summary>
/// The Postgres role store (<see cref="RolesPostgresRegistration"/>) as a Bazaar Component. It is a provider: the host composes it
/// in HostApplicationExtensions next to the roles feature, so this component declares the manifest and registers nothing itself.
/// </summary>
public sealed class RolesPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "roles-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:roles-postgres"],
        Description: "Postgres provider for roles, storing role definitions and grants in PostgreSQL.",
        Tags: ["auth", "data", "provider"]);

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
