using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedBootstrap;

/// <summary>The sealed-bootstrap-linux provider component. Registers the statx file identity reader; nothing on another OS.</summary>
public sealed class SealedBootstrapLinuxComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-bootstrap-linux",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["sealed-bootstrap"],
        Provides: ["sealed-bootstrap:provider:linux"],
        Description: "Linux file identity reader for sealed bootstrap; registers nothing on other systems.",
        Tags: ["security", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        services.AddLinuxSealedBootstrapProviders();
    }
}
