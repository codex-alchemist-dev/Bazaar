using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Lucky.Postgres;

/// <summary>
/// The Postgres provider of the I'm Feeling Lucky module (docs/design/26-fun-systems.md, section 6). It declares identity and the
/// edge to <c>lucky</c> only. Its registrations come from <see cref="LuckyPostgresRegistration.AddBazaarLuckyPostgres"/>, which the
/// host calls only when the Lucky module is enabled.
/// </summary>
public sealed class LuckyPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "lucky-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["lucky"],
        SoftDependsOn: ["agent-turns"],
        Provides: ["feature:lucky-postgres"],
        Description: "Postgres stores and the run sink for Lucky runs.",
        Tags: ["lucky", "postgres", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}
