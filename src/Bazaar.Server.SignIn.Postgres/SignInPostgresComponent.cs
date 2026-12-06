using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SignIn.Postgres;

/// <summary>
/// The Postgres handoff code store (<see cref="SignInPostgresServiceCollectionExtensions"/>) as a Bazaar Component. It is a provider: the
/// host composes it in HostApplicationExtensions after the sign-in feature, so this component declares the manifest and registers nothing itself.
/// </summary>
public sealed class SignInPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "signin-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["web-admin"],
        Provides: ["provider:signin-postgres"],
        Description: "Postgres store for sign-in handoff codes and durable admin panel sessions, the provider behind the sign-in feature.",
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
