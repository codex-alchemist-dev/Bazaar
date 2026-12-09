using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress.Postgres;

/// <summary>
/// The Postgres provider component of the vm-egress module. Binds the allowlist store to Postgres (approved rules and the kill-switch flag
/// with its epoch). Registered whether or not the egress feature is on; it needs an <c>NpgsqlDataSource</c> in the container, supplied by the host.
/// </summary>
public sealed class VmEgressPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-egress-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // Soft: an operator may switch the feature off, and the provider must then idle instead of failing the graph. The registration is a
        // Replace, so the order against the feature does not matter.
        DependsOn: [],
        SoftDependsOn: ["vm-egress"],
        Provides: ["provider:vm-egress-postgres"],
        Description: "Postgres provider for VM egress: the approved allowlist and the kill-switch flag.",
        Tags: ["vm", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarVmEgressPostgres();
    }
}
