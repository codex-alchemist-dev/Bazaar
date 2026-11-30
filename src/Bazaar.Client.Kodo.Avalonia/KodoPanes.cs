using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Kodo.Panes;

/// <summary>
/// The Kodo client module: the Status and Fleet pane modules a head composes to show the Monitor (doc 46 section 14). A head
/// hands in <see cref="KodoStatusPaneViewModel"/> and <see cref="KodoFleetPaneViewModel"/> through <c>PaneModuleContext.With</c>;
/// without one the pane reports that Kodo is not connected.
/// </summary>
public static class KodoPanes
{
    /// <summary>The Status and Fleet pane modules, in pager order.</summary>
    public static IReadOnlyList<IPaneModule> Modules { get; } = [new KodoStatusPaneModule(), new KodoFleetPaneModule()];

    /// <summary>The same pane modules over <paramref name="live"/>, for a head or a test that owns its own session.</summary>
    public static IReadOnlyList<IPaneModule> ModulesFor(KodoLiveSource live) => [new KodoStatusPaneModule(live), new KodoFleetPaneModule(live)];

    /// <summary>The proposed palette command with its mnemonic from <see cref="KodoMnemonics"/> (doc 46 section 14.4).</summary>
    internal static ClientCommandContribution Contribution(string commandId)
    {
        var mnemonic = KodoMnemonics.Proposed.Single(m => m.CommandId == commandId);
        return new ClientCommandContribution(mnemonic.CommandId, mnemonic.Title, mnemonic.Mnemonic);
    }
}

/// <summary>Registers the Kodo Status pane (<see cref="PaneKinds.KodoStatus"/>) and the command that opens it.</summary>
public sealed class KodoStatusPaneModule(KodoLiveSource? live = null) : IPaneModule, IClientModule
{
    private static readonly ClientCommandContribution _command = KodoPanes.Contribution(KodoMnemonics.StatusCommandId);

    // The "kodo" mnemonic opens the Monitor, which in this slice is the Status pane (doc 46 section 14.4).
    private static readonly ClientCommandContribution _monitor = KodoPanes.Contribution(KodoMnemonics.MonitorCommandId);

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(KodoStatusPaneModule), PaneKinds.KodoStatus, [PaneKinds.KodoStatus], ["ui:pane"], [_command.Id, _monitor.Id]);

    public string Id => PaneKinds.KodoStatus;

    /// <summary>Records the pane kind and its command, as the manifest declares them.</summary>
    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPaneKind(PaneKinds.KodoStatus);
        builder.AddCommand(_command);
        builder.AddCommand(_monitor);
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        var supplied = context.Get<KodoStatusPaneViewModel>();
        PaneCommandBindings.Open(context, _command.Id, PaneKinds.KodoStatus);
        PaneCommandBindings.Open(context, _monitor.Id, PaneKinds.KodoStatus);
        // A head's own model wins. Without one the pane reads the shared live session (doc 46 section 14.6): unobserved until the stream
        // feeds it, never healthy by default. The feed starts when the first pane opens.
        registry.Register(PaneKinds.KodoStatus, _ =>
        {
            KodoLiveSource source = live ?? KodoLiveSource.Shared;
            var pane = new KodoStatusPane(supplied ?? source.CreateStatusModel());
            source.Attach(pane);
            return pane;
        });
        registry.RegisterView<KodoStatusPane>(KodoPaneViews.Status);
    }
}

/// <summary>Registers the Kodo Fleet pane (<see cref="PaneKinds.KodoFleet"/>) and the command that opens it.</summary>
public sealed class KodoFleetPaneModule(KodoLiveSource? live = null) : IPaneModule, IClientModule
{
    private static readonly ClientCommandContribution _command = KodoPanes.Contribution(KodoMnemonics.FleetCommandId);

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(KodoFleetPaneModule), PaneKinds.KodoFleet, [PaneKinds.KodoFleet], ["ui:pane"], [_command.Id]);

    public string Id => PaneKinds.KodoFleet;

    /// <summary>Records the pane kind and its command, as the manifest declares them.</summary>
    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPaneKind(PaneKinds.KodoFleet);
        builder.AddCommand(_command);
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        var supplied = context.Get<KodoFleetPaneViewModel>();
        PaneCommandBindings.Open(context, _command.Id, PaneKinds.KodoFleet);
        registry.Register(PaneKinds.KodoFleet, _ => new KodoFleetPane(supplied ?? (live ?? KodoLiveSource.Shared).CreateFleetModel()));
        registry.RegisterView<KodoFleetPane>(KodoPaneViews.Fleet);
    }
}
