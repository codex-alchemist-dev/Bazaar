using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.CompanyMemory.Panes;

/// <summary>Registers the company memory decision chain pane (<see cref="PaneKinds.CompanyMemory"/>).</summary>
public sealed class CompanyMemoryPaneModule : IPaneModule, IClientModule
{
    public string Id => PaneKinds.CompanyMemory;

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(CompanyMemoryPaneModule), PaneKinds.CompanyMemory, [PaneKinds.CompanyMemory], ["ui:pane"]);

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
        registry.Register(PaneKinds.CompanyMemory, descriptor => new CompanyMemoryPaneViewModel(descriptor));
        registry.RegisterView<CompanyMemoryPaneViewModel>(CompanyMemoryPaneViews.DecisionChain);
    }
}
