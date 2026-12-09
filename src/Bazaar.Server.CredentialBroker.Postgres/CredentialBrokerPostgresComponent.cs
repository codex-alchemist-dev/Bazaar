using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Postgres;

/// <summary>
/// The Postgres provider of the credential broker (doc 48 section 10, PROPOSED). Its migrations live in the broker's namespace
/// <c>credential_broker</c> (folder <c>Sql/components/credential_broker</c>). <see cref="AddServices"/> adds the health contract and
/// registers the stores when an <c>NpgsqlDataSource</c> is already registered; with none the broker's unavailable stand-ins stay.
/// </summary>
public sealed class CredentialBrokerPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "credential-broker-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // column-seal: the revocation store seals broker_revocation.reason (doc 63 section 9), so it cannot run without the sealer.
        DependsOn: ["column-seal"],
        SoftDependsOn: ["credential-broker"],
        Provides: ["provider:credential-broker-postgres"],
        Description: "Postgres stores for the credential broker: agent grants, durable lease and secret revocations, rotation state, and staged rotation candidates.",
        Tags: ["secrets", "security", "data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddBazaarCredentialBrokerPostgres();
    }
}
