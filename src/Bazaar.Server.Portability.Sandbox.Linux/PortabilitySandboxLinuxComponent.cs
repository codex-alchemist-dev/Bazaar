using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Portability.Sandbox;

/// <summary>The Linux confinement provider of the portability parser sandbox (doc 44 section 8.3). It registers <see cref="LinuxParserConfinementProvider"/> as the parser confinement only on Linux; elsewhere it registers nothing, so the runner fails closed.</summary>
public sealed class PortabilitySandboxLinuxComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "portability-sandbox-linux",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["portability-sandbox"],
        Provides: ["portability-sandbox:linux-confinement"],
        EnabledByDefault: false,
        Description: "Linux confinement for the import parser sandbox; registers nothing on other systems, so the runner fails closed.",
        Tags: ["portability", "safety", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // The guard lives here, not in the Host. On another OS nothing is registered and the sandbox runner refuses to build.
        if (OperatingSystem.IsLinux())
        {
            services.TryAddSingleton<IParserConfinement>(_ => LinuxParserConfinementProvider.Create());
        }
    }
}
