using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEnvironment.Postgres;

/// <summary>
/// The Postgres provider component of the vm-environment module (doc 16 "Durable wait list", PROPOSED). Replaces the in-memory wait list so a
/// host restart still finds the agents whose VMs were not started or mounted yet. Needs an <c>NpgsqlDataSource</c> from the host.
/// </summary>
public sealed class VmEnvironmentPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-environment-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // Soft: the operator may switch the feature off; the provider then idles. The registration is a Replace, so order does not matter.
        DependsOn: [],
        SoftDependsOn: ["vm-environment"],
        Provides: ["provider:vm-environment-postgres"],
        Description: "Postgres provider for the VM environment convergence wait list.",
        Tags: ["vm", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddBazaarVmEnvironmentPostgres();
    }
}
