using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AccountApproval.Postgres;

/// <summary>
/// The Postgres account approval store (<see cref="AccountApprovalPostgresServiceCollectionExtensions"/>) as a Bazaar Component. It is a
/// provider: the host composes it in HostApplicationExtensions after the account approval feature, so this component declares the manifest
/// and registers nothing itself.
/// </summary>
public sealed class AccountApprovalPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "account-approval-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:account-approval-postgres"],
        Description: "Postgres provider for account approval requests and site vote outcomes, stored in PostgreSQL.",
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
