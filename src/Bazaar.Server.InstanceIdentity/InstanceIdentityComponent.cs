using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.InstanceIdentity;

/// <summary>
/// The instance-identity module (docs/design/48 section 12, PROPOSED): it runs the idempotent creation of the instance id at startup. The
/// same creation also runs as a setup step, registered by the setup composition roots with <see cref="InstanceIdentityServiceCollectionExtensions.AddInstanceIdentitySetup"/>.
/// Both exist because a new install gets its id when setup applies, and an install set up earlier gets it at its next start. The store is
/// a provider module (<c>Bazaar.Server.InstanceIdentity.Postgres</c>).
/// </summary>
public sealed class InstanceIdentityComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "instance-identity",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["remote"],
        SoftDependsOn: ["instance-identity-postgres", "setup"],
        Provides: ["instance-identity"],
        Description: "Creates the instance id once (a UUIDv7 in privacy_settings), at setup and at startup, and exposes it read-only.",
        Tags: ["privacy", "identity", "setup"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddHostedService(sp => new InstanceIdentityStartup(sp.GetService<IInstanceIdProvisioner>(), sp.GetService<TimeProvider>()));
    }
}

/// <summary>Registration of the setup step, for the composition roots that build the setup applier.</summary>
public static class InstanceIdentityServiceCollectionExtensions
{
    /// <summary>Adds <see cref="InstanceIdentityStep"/> as an <see cref="ISetupStep"/>. Needs an <see cref="IInstanceIdProvisioner"/> (the Postgres provider). Nothing is resolved here.</summary>
    public static IServiceCollection AddInstanceIdentitySetup(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ISetupStep>(sp => new InstanceIdentityStep(sp.GetRequiredService<IInstanceIdProvisioner>()));
        return services;
    }
}
