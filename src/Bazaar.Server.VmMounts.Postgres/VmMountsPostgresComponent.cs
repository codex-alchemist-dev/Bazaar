using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmMounts.Postgres;

/// <summary>
/// The Postgres provider component of the vm-mounts module. Binds the scoped mount and canary stores to Postgres. Registered whether or not the mount root is configured; the manager is built only when it is. It needs an <c>NpgsqlDataSource</c> in the container, supplied by the host.
/// </summary>
public sealed class VmMountsPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-mounts-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // Soft: an operator may switch the feature off, and the provider must then idle instead of failing the graph. Every registration here is a
        // Replace or a TryAdd with no competing default, so the order against the feature does not matter.
        DependsOn: [],
        SoftDependsOn: ["vm-mounts"],
        Provides: ["provider:vm-mounts-postgres"],
        Description: "Postgres provider for scoped VM mounts, storing mounts and canaries.",
        Tags: ["vm", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarVmMountsPostgres();
    }
}
