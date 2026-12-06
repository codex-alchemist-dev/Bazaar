using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Setup.Naming;

/// <summary>
/// Bazaar's setup naming as a component (docs/design/BAZAAR-COMPONENTS.md). It is listed in the host's distribution manifest, so the host
/// loads it with the other components. It registers no services: the naming object is a fixed value the setup code reads through
/// <see cref="BazaarSetupNaming.Options"/>. Enabled by default.
/// </summary>
public sealed class BazaarSetupNamingComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "setup-naming",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["setup:naming"],
        EnabledByDefault: true,
        Description: "Bazaar's own setup names, first-run and template sections, and setup file migration, handed to Module.Setup as one naming object.",
        Tags: ["setup"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}
