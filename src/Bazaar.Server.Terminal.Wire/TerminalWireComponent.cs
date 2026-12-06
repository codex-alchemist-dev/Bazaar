using Bazaar.Server.Modules.Health;
using Bazaar.Server.Terminal.Abstractions;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Terminal.Wire;

/// <summary>
/// Carries server terminals over the wire (docs/design/55, section 6.1 [PROPOSED]; doc 16, C31) as a Bazaar Component: the
/// <c>pane.frame</c> request handler and the owner-only gate for the <c>pane:</c> stream prefix. It depends on <c>terminal</c> for the
/// broker and soft-depends on <c>wire</c>: without the wire module the handler and the gate are never called.
/// </summary>
public sealed class TerminalWireComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "terminal-wire",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["terminal"],
        Provides: ["terminal:wire"],
        SoftDependsOn: ["wire", "terminal-vms"],
        Description: "Carries server terminals over the wire: the pane.frame handler and the owner-only pane stream gate.",
        Tags: ["terminal", "wire", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleHealth(Manifest);
        services.AddSingleton<PaneFrameHandler>(sp => new PaneFrameHandler(
            sp.GetRequiredService<ITerminalBroker>(),
            sp.GetRequiredService<ITerminalTargetResolver>(),
            sp.GetService<TimeProvider>()));
        services.AddSingleton<IWireRequestHandler>(sp => sp.GetRequiredService<PaneFrameHandler>());
        services.AddSingleton<IStreamPrefixGate, PaneStreamGate>();
    }
}
