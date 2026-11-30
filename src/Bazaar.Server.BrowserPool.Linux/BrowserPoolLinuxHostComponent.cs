using Bazaar.Server.BrowserPool.Abstractions;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.BrowserPool.Linux;

/// <summary>
/// The Linux pool VM host as a Bazaar Component (docs/design/59, section 7). On Linux it replaces the pool's fail-closed
/// <see cref="IPoolVmHost"/> with one <see cref="LinuxPoolVmHost"/>, also exposed as <see cref="IPoolDevToolsPipes"/>. On any other
/// OS it registers nothing, so the pool keeps its fail-closed default, except that it turns off the systemd-run setting, which has
/// no meaning there (<see cref="IgnoreSystemdRunOffLinux"/>). The module may load before or after the pool: it removes
/// any earlier registration of the two ports, and the pool only adds its default when none exists.
/// </summary>
public sealed class BrowserPoolLinuxHostComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "browser-pool-linux-host",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["browser-pool"],
        Provides: ["browser-pool:linux-host"],
        Description: "Linux pool VM host. Runs browser sessions in Linux VMs in place of the pool's fail-closed default.",
        Tags: ["browser", "vm"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        AddServices(services, configuration, OperatingSystem.IsLinux());
    }

    internal static void AddServices(IServiceCollection services, IConfiguration configuration, bool isLinux)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!isLinux)
        {
            // systemd-run is Linux only and no wrapper is registered here, so the default (true) would refuse every launch. Ignore it instead.
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<BrowserPoolOptions>, IgnoreSystemdRunOffLinux>());
            return;
        }

        // Bound once, at startup, so a bad setting stops the host rather than the first browser.
        LinuxPoolHostOptions options = LinuxPoolHostOptions.Bind(configuration);
        services.AddSingleton(options);
        services.RemoveAll<IPoolVmHost>();
        services.RemoveAll<IPoolDevToolsPipes>();
        services.AddSingleton(sp =>
        {
            BrowserPoolOptions pool = sp.GetRequiredService<IOptions<BrowserPoolOptions>>().Value;
            return new LinuxPoolVmHost(rules => NftablesRules.Render(rules, pool), options);
        });
        services.AddSingleton<IPoolVmHost>(sp => sp.GetRequiredService<LinuxPoolVmHost>());
        services.AddSingleton<IPoolDevToolsPipes>(sp => sp.GetRequiredService<LinuxPoolVmHost>());
        services.AddSingleton<IPoolLaunchWrapper, SystemdRunLaunchWrapper>();
        services.AddSingleton<IPoolHostPaths>(sp => sp.GetRequiredService<LinuxPoolHostOptions>());
    }
}
