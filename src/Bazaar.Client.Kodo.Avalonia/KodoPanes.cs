using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Kodo;

/// <summary>
/// The Kodo client module: the Status and Fleet pane modules a head composes to show the Monitor (doc 46 section 14). A head
/// hands in <see cref="KodoStatusPaneViewModel"/> and <see cref="KodoFleetPaneViewModel"/> through <c>PaneModuleContext.With</c>;
/// without one the pane reports that Kodo is not connected.
/// </summary>
public static class KodoPanes
{
    /// <summary>The Status and Fleet pane modules, in pager order.</summary>
    public static IReadOnlyList<IPaneModule> Modules { get; } = [new KodoStatusPaneModule(), new KodoFleetPaneModule()];

    /// <summary>The proposed palette command with its mnemonic from <see cref="KodoMnemonics"/> (doc 46 section 14.4).</summary>
    internal static ClientCommandContribution Contribution(string commandId)
    {
        var mnemonic = KodoMnemonics.Proposed.Single(m => m.CommandId == commandId);
        return new ClientCommandContribution(mnemonic.CommandId, mnemonic.Title, mnemonic.Mnemonic);
    }
}

/// <summary>Registers the Kodo Status pane (<see cref="PaneKinds.KodoStatus"/>) and the command that opens it.</summary>
public sealed class KodoStatusPaneModule : IPaneModule, IClientModule
{
    private static readonly ClientCommandContribution _command = KodoPanes.Contribution(KodoMnemonics.StatusCommandId);

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(KodoStatusPaneModule), PaneKinds.KodoStatus, [PaneKinds.KodoStatus], ["ui:pane"], [_command.Id]);

    public string Id => PaneKinds.KodoStatus;

    /// <summary>Records the pane kind and its command, as the manifest declares them.</summary>
    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPaneKind(PaneKinds.KodoStatus);
        builder.AddCommand(_command);
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        var model = context.Get<KodoStatusPaneViewModel>();
        PaneCommandBindings.Open(context, _command.Id, PaneKinds.KodoStatus);
        registry.Register(PaneKinds.KodoStatus, _ => new KodoStatusPane(model));
        registry.RegisterView<KodoStatusPane>(KodoPaneViews.Status);
    }
}

/// <summary>Registers the Kodo Fleet pane (<see cref="PaneKinds.KodoFleet"/>) and the command that opens it.</summary>
public sealed class KodoFleetPaneModule : IPaneModule, IClientModule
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

        var model = context.Get<KodoFleetPaneViewModel>();
        PaneCommandBindings.Open(context, _command.Id, PaneKinds.KodoFleet);
        registry.Register(PaneKinds.KodoFleet, _ => new KodoFleetPane(model));
        registry.RegisterView<KodoFleetPane>(KodoPaneViews.Fleet);
    }
}
