using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Approvals.Postgres;

/// <summary>
/// The Postgres provider of the approvals module. Declares identity and edges only; its services are registered by host composition, so this adds no registration.
/// </summary>
public sealed class ApprovalsPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "approvals-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["approvals"],
        Provides: ["feature:approvals-postgres"],
        Description: "Postgres provider for the approvals module, which keeps approval records in PostgreSQL.",
        Tags: ["approvals", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
