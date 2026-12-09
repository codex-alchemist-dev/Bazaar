using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Observatory;

/// <summary>
/// Registers the Observatory pane (<see cref="PaneKinds.Observatory"/>, docs/design/23 Client views) and the command that opens it. A head may
/// hand in its own <see cref="IObservatoryFeed"/> through <c>PaneModuleContext.With</c>; without one the pane reads the server in effect
/// (<see cref="ClientServer.Current"/>). When that server has no Observatory the pane says so and shows no figures.
/// </summary>
public sealed class ObservatoryPaneModule : IPaneModule, IClientModule
{
    /// <summary>Command id that opens the pane.</summary>
    public const string OpenCommandId = "nav.observatory";

    /// <summary>The commands this module contributes, with their default mnemonics.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Observatory", "observatory"),
    ];

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(ObservatoryPaneModule), PaneKinds.Observatory, [PaneKinds.Observatory], ["ui:pane"], Commands.Select(c => c.Id).ToArray());

    public string Id => PaneKinds.Observatory;

    /// <summary>Records the pane kind and its command, as the manifest declares them.</summary>
    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var kind in builder.Manifest.PaneKinds)
        {
            builder.AddPaneKind(kind);
        }

        foreach (var command in Commands)
        {
            builder.AddCommand(command);
        }
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        var supplied = context.Get<IObservatoryFeed>();
        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.Observatory);
        registry.Register(PaneKinds.Observatory, descriptor =>
            new ObservatoryPaneViewModel(supplied ?? HttpObservatoryFeed.Create(ClientServer.Current), string.IsNullOrWhiteSpace(descriptor.Title) ? "Observatory" : descriptor.Title));
        registry.RegisterView<ObservatoryPaneViewModel>(ObservatoryPaneView.Create);
    }
}
