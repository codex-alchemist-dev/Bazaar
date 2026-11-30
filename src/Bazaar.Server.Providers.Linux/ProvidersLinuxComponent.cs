using Bazaar.Server.Modules.Health;
using Bazaar.Server.Secrets;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Providers.Linux;

/// <summary>The providers-linux component (Provider). It registers the systemd-creds platform secret resolver on Linux.</summary>
public sealed class ProvidersLinuxComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "providers-linux",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["providers:provider:linux"],
        Description: "Linux platform provider that resolves secrets through systemd-creds.",
        Tags: ["secrets", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // The systemd-creds resolver is the Linux platform secret resolver (doc 03). The guard keeps a non-Linux host from registering it.
        if (OperatingSystem.IsLinux())
        {
            services.AddSingleton<IPlatformSecretResolver, SystemdCredsSecretResolver>();
        }
    }
}
