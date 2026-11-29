using Bazaar.Server.Secrets;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Providers.Windows;

/// <summary>The providers-windows component (Provider). It registers the DPAPI platform secret resolver on Windows.</summary>
public sealed class ProvidersWindowsComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "providers-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["providers:provider:windows"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // The DPAPI resolver is the Windows platform secret resolver (doc 03). The guard keeps a non-Windows host from registering it.
        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<IPlatformSecretResolver, DpapiSecretResolver>();
        }
    }
}
