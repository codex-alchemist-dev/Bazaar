using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedBootstrap;

/// <summary>The sealed-bootstrap-windows provider component. Registers the file identity reader; nothing on another OS.</summary>
public sealed class SealedBootstrapWindowsComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-bootstrap-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["sealed-bootstrap"],
        Provides: ["sealed-bootstrap:provider:windows"],
        Description: "Windows file identity reader for sealed bootstrap; registers nothing on other systems.",
        Tags: ["security", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        services.AddWindowsSealedBootstrapProviders();
    }
}
