using System.Runtime.Versioning;
using Bazaar.Components.ManagedPostgres;
using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Providers.Windows.Postgres;
using Bazaar.Server.Secrets;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Providers.Windows;

/// <summary>The providers-windows component (Provider). It registers the DPAPI platform secret resolver and the managed PostgreSQL DPAPI store and access restrictor on Windows.</summary>
public sealed class ProvidersWindowsComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "providers-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["providers:provider:windows"],
        Description: "Windows platform provider that resolves secrets with DPAPI and sets up the DPAPI store and access restrictor for managed PostgreSQL.",
        Tags: ["secrets", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // The DPAPI resolver is the Windows platform secret resolver (doc 03). The guard keeps a non-Windows host from registering it.
        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<IPlatformSecretResolver, DpapiSecretResolver>();
            AddManagedPostgresPlatform(services, configuration);
        }
    }

    // Called only behind the IsWindows guard above, so the Windows-only store and restrictor are safe to construct.
    [SupportedOSPlatform("windows")]
    private static void AddManagedPostgresPlatform(IServiceCollection services, IConfiguration configuration)
    {
        var passwordPath = (configuration.GetSection(ManagedPostgresOptions.SectionName).Get<ManagedPostgresOptions>() ?? new ManagedPostgresOptions())
            .ResolvedPasswordStorePath;
        services.TryAddSingleton<IManagedPasswordStore>(new DpapiManagedPasswordStore(passwordPath));
        services.TryAddSingleton<IDataDirectoryAccessRestrictor>(new WindowsDataDirectoryAccessRestrictor());
    }
}
