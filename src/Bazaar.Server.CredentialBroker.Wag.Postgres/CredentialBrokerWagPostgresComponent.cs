using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Wag.Postgres;

/// <summary>
/// The Postgres provider of the WAG grant detail (doc 97 items 3 and 4, doc 48 section 10 "Grant shape", PROPOSED). Optional, like the module it
/// serves. Its migrations live in the namespace <c>credential_broker_wag_postgres</c> (folder <c>Sql/components/credential_broker_wag_postgres</c>)
/// and need the <c>credential_broker</c> namespace first (the table is joined to <c>broker_agent_grant</c>).
/// </summary>
public sealed class CredentialBrokerWagPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "credential-broker-wag-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["credential-broker-postgres", "credential-broker-wag"],
        Provides: ["provider:credential-broker-wag-postgres"],
        EnabledByDefault: false,
        Description: "Postgres store for the WAG grant detail: authorization server, token endpoint, resources and scopes per grant.",
        Tags: ["secrets", "security", "data", "provider", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddBazaarCredentialBrokerWagPostgres();
    }
}
