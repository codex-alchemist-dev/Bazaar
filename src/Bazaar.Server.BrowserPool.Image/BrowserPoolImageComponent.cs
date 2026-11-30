using Bazaar.Server.BrowserPool.Abstractions;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.BrowserPool.Image;

/// <summary>
/// The pool VM image check as a Bazaar Component (docs/design/59, section 11). On Linux it registers a readiness check that the pool
/// consults before every session, so a VM without its programs, directories or <c>bwrap</c> AppArmor profile refuses sessions. On any
/// other OS it registers nothing. It reads the host's paths through <see cref="IPoolHostPaths"/>, which the Linux host component registers.
/// </summary>
public sealed class BrowserPoolImageComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "browser-pool-image",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["browser-pool", "browser-pool-linux-host"],
        Provides: ["browser-pool:image-readiness"],
        Description: "Checks the Linux pool VM image before each browser session and refuses sessions on an image that is not ready.",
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
            return;
        }

        // Bound once, at startup, so a bad setting stops the host rather than the first browser. The host's paths come from the
        // IPoolHostPaths seam that the Linux host registers, so this module never references that provider project.
        PoolImageOptions image = PoolImageOptions.Bind(configuration);
        services.AddSingleton(image);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IPoolImageFileSystem, PhysicalPoolImageFileSystem>();
        services.AddSingleton<IPoolReadinessCheck>(sp =>
        {
            BrowserPoolOptions pool = sp.GetRequiredService<IOptions<BrowserPoolOptions>>().Value;
            IPoolHostPaths host = sp.GetRequiredService<IPoolHostPaths>();
            return new PoolImageReadinessCheck(
                PoolImageRequirements.From(pool, host, image),
                sp.GetRequiredService<IPoolImageFileSystem>(),
                image,
                sp.GetRequiredService<TimeProvider>());
        });
    }
}
