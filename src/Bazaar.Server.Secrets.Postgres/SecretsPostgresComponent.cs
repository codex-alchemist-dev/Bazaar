using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Secrets.Postgres;

/// <summary>
/// The Postgres secret store adapters as a Bazaar Component. It is a provider: the host composes them in SecretStoreCompositionExtensions
/// only when the KEK is set, so this component declares the manifest and registers nothing itself.
/// </summary>
public sealed class SecretsPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "secrets-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:secrets-postgres"],
        Description: "Postgres secret store adapters that keep encrypted secrets, composed only when the key encryption key is set.",
        Tags: ["secrets", "data", "provider"]);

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
