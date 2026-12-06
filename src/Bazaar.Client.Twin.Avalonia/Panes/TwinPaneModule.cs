using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Twin.Panes;

/// <summary>Registers the Digital Twin project card pane (<see cref="PaneKinds.Twin"/>).</summary>
public sealed class TwinPaneModule : IPaneModule, IClientModule
{
    public string Id => PaneKinds.Twin;

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(TwinPaneModule), PaneKinds.Twin, [PaneKinds.Twin], ["ui:pane"]);

    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var kind in builder.Manifest.PaneKinds)
        {
            builder.AddPaneKind(kind);
        }
    }

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        registry.Register(PaneKinds.Twin, descriptor => new TwinPaneViewModel(descriptor));
        registry.RegisterView<TwinPaneViewModel>(TwinPaneViews.Card);
    }
}
