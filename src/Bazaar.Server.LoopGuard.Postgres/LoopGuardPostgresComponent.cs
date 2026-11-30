using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.LoopGuard.Postgres;

/// <summary>
/// The Postgres provider component of the loop-guard module. Binds the loop guard event store to Postgres. It needs an <c>NpgsqlDataSource</c> in the container, supplied by the host.
/// </summary>
public sealed class LoopGuardPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "loop-guard-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["loop-guard"],
        Provides: ["provider:loop-guard-postgres"],
        Description: "Postgres provider for the loop guard, storing guard events.",
        Tags: ["agents", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarLoopGuardPostgres();
    }
}
