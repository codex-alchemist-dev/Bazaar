using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Constellation.Postgres;

/// <summary>The constellation Postgres provider component manifest. The host composes its stores through its existing methods; this class declares the manifest and registers nothing.</summary>
public sealed class ConstellationPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "constellation-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // A store for constellation is meaningless without it. Memory reads and graph writes are audited, so audit is hard too (section 4.3, case A).
        DependsOn: ["constellation", "audit", "vault"],
        Provides: ["constellation:provider:postgres"],
        Description: "Postgres provider that stores the Constellation graph data for the Constellation module.",
        Tags: ["constellation", "provider", "data"]);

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
