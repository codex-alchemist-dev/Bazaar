using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Watchdog;

/// <summary>
/// Registers the Watchdog Monitor sub-view (docs/design/75 WP15) and its command (<c>kwatch</c>, next to the Kodo Monitor mnemonics). The
/// module is optional, so it is off unless the head enables it. A head hands in an <see cref="IWatchdogFeed"/> through
/// <c>PaneModuleContext.With</c>; without one the sub-view says it is not connected.
/// </summary>
public sealed class WatchdogPaneModule : IPaneModule, IClientModule
{
    /// <summary>Optional module: a head lists it only when the company's module list names it.</summary>
    public const bool EnabledByDefault = false;

    public const string OpenCommandId = "nav.watchdog";

    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Watchdog", "kwatch"),
    ];

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(WatchdogPaneModule), PaneKinds.Watchdog, [PaneKinds.Watchdog], ["ui:pane"], Commands.Select(c => c.Id).ToArray(), enabledByDefault: EnabledByDefault, softDependsOn: [PaneKinds.KodoStatus]);

    public string Id => PaneKinds.Watchdog;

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

        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.Watchdog);
        var feed = context.Get<IWatchdogFeed>();
        var time = context.Get<TimeProvider>();
        registry.Register(PaneKinds.Watchdog, d => new WatchdogPaneViewModel(feed, time, null, string.IsNullOrWhiteSpace(d.Title) ? null : d.Title));
        registry.RegisterView<WatchdogPaneViewModel>(WatchdogPaneView.Create);
    }
}
