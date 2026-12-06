using Bazaar.Server.Modules.Health;
using Bazaar.Server.Terminal.Abstractions;
using Bazaar.Server.VmTransport;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Terminal.Vms;

/// <summary>
/// Gives the terminal module its VM backend (docs/design/55, section 3, "Seam") as a Bazaar Component: it registers
/// <see cref="VmGuestPtyChannel"/> as <see cref="IGuestPtyChannel"/> over the guest transport's <see cref="IGuestChannelDirectory"/>
/// (resolved when first needed; a missing directory leaves the channel unavailable and the broker fails closed).
/// </summary>
/// <remarks>
/// The terminal module registers its own fail-closed channel with <c>TryAdd</c>, so this component depends on <c>terminal</c> to start after
/// it and then replaces that registration.
/// </remarks>
public sealed class TerminalVmsComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "terminal-vms",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["terminal"],
        Provides: ["terminal:vm-channel", "terminal:vm-targets"],
        SoftDependsOn: ["vms", "vm-transport"],
        Description: "Gives the terminal broker its VM backend by registering a guest terminal channel over the guest transport.",
        Tags: ["vm"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // Replace, not TryAdd: the terminal module's "no backend" default is already registered by the time this runs.
        services.RemoveAll<IGuestPtyChannel>();
        services.AddSingleton<IGuestPtyChannel>(sp => new VmGuestPtyChannel(sp.GetService<IGuestChannelDirectory>()));
        services.RemoveAll<ITerminalTargetResolver>();
        services.AddSingleton<ITerminalTargetResolver>(sp => new VmTerminalTargetResolver(sp.GetService<IGuestChannelDirectory>()));
    }
}
