using System.Runtime.Versioning;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Portability.Sandbox;

/// <summary>The Windows job-object confinement provider of the portability parser sandbox (doc 44 section 8.3). It registers <see cref="WindowsParserConfinementProvider"/> as the parser confinement only on Windows; elsewhere it registers nothing, so the runner fails closed.</summary>
public sealed class PortabilitySandboxWindowsComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "portability-sandbox-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["portability-sandbox"],
        Provides: ["portability-sandbox:windows-confinement"],
        EnabledByDefault: false,
        Description: "Windows job-object confinement for the import parser sandbox; registers nothing on other systems, so the runner fails closed.",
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
        if (OperatingSystem.IsWindows())
        {
            services.TryAddSingleton(CreateConfinement());
        }
    }

    // Called only behind the IsWindows guard above, so the platform-specific call is safe.
    [SupportedOSPlatform("windows")]
    private static IParserConfinement CreateConfinement() => WindowsParserConfinementProvider.Create();
}
