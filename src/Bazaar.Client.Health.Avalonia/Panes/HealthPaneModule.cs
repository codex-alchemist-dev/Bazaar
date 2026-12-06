using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Health.Panes;

/// <summary>Registers the project health pane (<see cref="PaneKinds.Health"/>).</summary>
public sealed class HealthPaneModule : IPaneModule, IClientModule
{
    public string Id => PaneKinds.Health;

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(HealthPaneModule), PaneKinds.Health, [PaneKinds.Health], ["ui:pane"]);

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
        registry.Register(PaneKinds.Health, descriptor => new HealthPaneViewModel(descriptor));
        registry.RegisterView<HealthPaneViewModel>(HealthPaneViews.Health);
    }
}
