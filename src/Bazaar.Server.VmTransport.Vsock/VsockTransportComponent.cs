using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmTransport.Vsock;

/// <summary>
/// The AF_VSOCK guest transport as a Bazaar Component (doc 16 WP7). It registers one <see cref="IGuestConnectionListener"/> (TryAdd, so a host
/// override wins). It does not choose the OS: the host decides whether to register it.
/// </summary>
public sealed class VsockTransportComponent : ICdaxModule
{
    /// <summary>The manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-transport-vsock",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["vm-transport"],
        Provides: ["vm-transport:vsock"],
        Description: "AF_VSOCK transport for reaching guest VMs over vsock.",
        Tags: ["vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarVmTransportVsock();
    }
}

/// <summary>Registration of the AF_VSOCK guest transport provider.</summary>
public static class VsockTransportRegistration
{
    /// <summary>
    /// Registers the vsock listener on the default port. It binds nothing until the first wait, and a wait on a host without AF_VSOCK throws
    /// <see cref="PlatformNotSupportedException"/>. Registration is TryAdd. The caller decides whether the host is Linux; this method does not check the OS.
    /// </summary>
    public static IServiceCollection AddBazaarVmTransportVsock(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IGuestConnectionListener>(_ => new VsockListener());
        return services;
    }
}
