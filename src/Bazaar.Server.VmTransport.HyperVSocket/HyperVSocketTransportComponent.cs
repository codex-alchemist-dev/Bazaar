using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.VmTransport.HyperVSocket;

/// <summary>
/// The Hyper-V socket guest transport as a Bazaar Component (doc 16 WP7). It registers one <see cref="IGuestConnectionListener"/> (TryAdd, so a host
/// override wins) that reads the service GUID setting, and the setting itself. It does not choose the OS: the host decides whether to register it.
/// </summary>
public sealed class HyperVSocketTransportComponent : ICdaxModule
{
    /// <summary>The manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-transport-hyperv-socket",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["vm-transport"],
        Provides: ["vm-transport:hyperv-socket"],
        Description: "Hyper-V socket transport for reaching guest VMs over a configured service GUID.",
        Tags: ["vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarVmTransportHyperVSocket();
    }
}

/// <summary>Registration of the Hyper-V socket guest transport provider.</summary>
public static class HyperVSocketTransportRegistration
{
    /// <summary>
    /// Registers the Hyper-V socket listener (through <see cref="IHyperVServiceGuidSource"/>, which the host must register) and the
    /// <c>vm.transport.service_guid</c> setting contribution. Neither binds a socket until the first wait. Every registration is TryAdd.
    /// The caller decides whether the host is Windows; this method does not check the OS.
    /// </summary>
    public static IServiceCollection AddBazaarVmTransportHyperVSocket(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, VmTransportSettingContribution>());
        services.TryAddSingleton<IGuestConnectionListener>(sp => new SettingBackedHvSocketListener(
            sp.GetRequiredService<IHyperVServiceGuidSource>(),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger<SettingBackedHvSocketListener>(),
            options => new HvSocketListener(options)));
        return services;
    }
}
