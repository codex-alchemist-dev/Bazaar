using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
        // The GitHub App key store seals its keys with the KEK (IKekProvider, ISoulDekStore), so this provider needs identity-kek.
        DependsOn: ["identity-kek"],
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
    }
}
