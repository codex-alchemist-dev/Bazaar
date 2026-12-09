using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// The Postgres identity provider as a Bazaar Component. It registers the read-only <see cref="ICredentialDirectory"/>
/// (<see cref="PostgresCredentialDirectory"/>, TryAdd). The host still composes the credential lease store in HostApplicationExtensions,
/// and the signing key store only under remote auth, so those are not registered here.
/// </summary>
public sealed class IdentityPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["secrets", "identity-kek"],
        Provides: ["provider:identity-postgres"],
        Description: "Postgres identity provider with the read-only credential directory that the identity service looks people up in.",
        Tags: ["identity", "provider", "data"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarPostgresCredentialDirectory();
        services.TryAddSingleton<Cdax.Identity.Signing.ISigningKeyStore>(sp => new PostgresAsymmetricKeyStore(sp.GetRequiredService<Npgsql.NpgsqlDataSource>()));
        // The sealed private keys move off a retained KEK generation in the re-wrap pass (doc 14, "Retired generation cleanup and the re-wrap pass").
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKekKeyedRewrapStore, PostgresAsymmetricKeyRewrapStore>(
            sp => new PostgresAsymmetricKeyRewrapStore(sp.GetRequiredService<Npgsql.NpgsqlDataSource>())));
    }
}
