using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Vms.Postgres;

/// <summary>
/// The Postgres provider component of the vms module. Binds the environment repository and the VM audit writer to Postgres. It needs an <c>NpgsqlDataSource</c> in the container, supplied by the host.
/// </summary>
public sealed class VmsPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vms-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // Soft: an operator may switch the feature off, and the provider must then idle instead of failing the graph. Every registration here is a
        // Replace or a TryAdd with no competing default, so the order against the feature does not matter.
        DependsOn: [],
        SoftDependsOn: ["vms"],
        Provides: ["provider:vms-postgres"],
        Description: "Postgres provider for the VM module, storing environments, VMs and golden images.",
        Tags: ["vm", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarVmsPostgres();
    }
}
