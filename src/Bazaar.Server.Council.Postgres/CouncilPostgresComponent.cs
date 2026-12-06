using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Council.Postgres;

/// <summary>
/// The Postgres provider of the Council. It declares identity and its edges only. Its registrations come from
/// <see cref="CouncilPostgresRegistration.AddBazaarCouncilPostgres"/>, which the host calls next to the Council component.
/// </summary>
public sealed class CouncilPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: CouncilPostgresManifest.ProviderId,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["council"],
        // Soft: the reasoning cipher seals under the KEK (identity-kek). Without it sealing and opening fail closed, and nothing is
        // stored in clear (docs/design/BAZAAR-COMPONENTS.md section 4.3).
        SoftDependsOn: ["identity-kek"],
        Provides: ["feature:council-postgres"],
        Description: "Postgres store, GC membership read, reasoning cipher and health sources for the Council.",
        Tags: ["company", "postgres", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}
