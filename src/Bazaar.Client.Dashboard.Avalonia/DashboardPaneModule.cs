using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Dashboard;

/// <summary>Registers the start-screen dashboard (<see cref="PaneKinds.Dashboard"/>).</summary>
public sealed class DashboardPaneModule : IPaneModule, IClientModule
{
    /// <summary>Command id that opens the dashboard.</summary>
    public const string OpenCommandId = "nav.dashboard";

    /// <summary>The commands this module contributes, with their default mnemonics.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Dashboard", "dashboard"),
    ];

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(DashboardPaneModule), PaneKinds.Dashboard, [PaneKinds.Dashboard], ["ui:pane", "wire:gc.history", "wire:kanban.read"], Commands.Select(c => c.Id).ToArray());

    /// <summary>Records the pane kinds this module registers, as its manifest declares them.</summary>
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

    public string Id => PaneKinds.Dashboard;

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.Dashboard);
        // A queue row drills into its pane or chat (doc 100 section 4); what opens it is looked up when the row is opened.
        registry.Register(PaneKinds.Dashboard, descriptor => new DashboardPaneViewModel(descriptor, item => OpenItem(item, registry, context)));
        registry.RegisterView<DashboardPaneViewModel>(DashboardPaneView.Create);
    }

    /// <summary>
    /// Opens where <paramref name="item"/> lives. A row with a key runs that key through the head's key layer (<see cref="DashboardDrill"/>),
    /// exactly as typing it would: <c>unread</c> opens the first unread chat, <c>pulls</c> the pull-requests pane. A row with no key, a
    /// key no command has now (a remap moved it), or no key layer yet, shows its pane through the head's navigator when that pane is
    /// installed. Anything else shows <see cref="WaitingItem.NothingOpensNotice"/> in the status bar (doc 100 section 3.5), or in the log
    /// when the head gave no status bar. Returns true when something was asked to open the item.
    /// </summary>
    internal static bool OpenItem(WaitingItem item, PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);
        var drill = context.Get<DashboardDrill>();
        if (item.Keys is { } keys && drill is not null && drill.Run(keys))
        {
            return true;
        }

        if (item.PaneKind is { } kind && registry.Contains(kind) && context.Get<IPaneNavigator>() is { } navigator && navigator.Show(kind))
        {
            return true;
        }

        if (drill?.Notice(item.NothingOpensNotice) != true)
        {
            context.Report?.Invoke(item.NothingOpensNotice);
        }

        return false;
    }
}
