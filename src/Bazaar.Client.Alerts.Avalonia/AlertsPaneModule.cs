using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Alerts;

/// <summary>
/// Registers the Alerts pane (<see cref="PaneKinds.Alerts"/>, docs/design/96 section 7, WP-A6) and the command that opens it. A head may
/// hand in its own <see cref="IAlertFeed"/> through <c>PaneModuleContext.With</c>; without one the pane reads the server in effect
/// (<see cref="ClientServer.Current"/>). When that server has no alerts module the pane says so and shows no tile.
/// </summary>
public sealed class AlertsPaneModule : IPaneModule, IClientModule
{
    /// <summary>Command id that opens the pane.</summary>
    public const string OpenCommandId = "nav.alerts";

    /// <summary>The commands this module contributes, with their default mnemonics.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Alerts", "alerts"),
    ];

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(AlertsPaneModule), PaneKinds.Alerts, [PaneKinds.Alerts], ["ui:pane"], Commands.Select(c => c.Id).ToArray());

    public string Id => PaneKinds.Alerts;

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

        var supplied = context.Get<IAlertFeed>();
        var time = context.Get<TimeProvider>();
        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.Alerts);
        registry.Register(PaneKinds.Alerts, descriptor =>
            new AlertsPaneViewModel(supplied ?? HttpAlertFeed.Create(ClientServer.Current), time, null, string.IsNullOrWhiteSpace(descriptor.Title) ? "Alerts" : descriptor.Title));
        registry.RegisterView<AlertsPaneViewModel>(AlertsPaneView.Create);
    }
}
