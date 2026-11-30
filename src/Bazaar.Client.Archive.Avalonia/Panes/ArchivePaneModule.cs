using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Archive.Panes;

/// <summary>Registers the read-only Archive book (<see cref="PaneKinds.Archive"/>).</summary>
public sealed class ArchivePaneModule : IPaneModule, IClientModule
{
    public string Id => PaneKinds.Archive;

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(ArchivePaneModule), PaneKinds.Archive, [PaneKinds.Archive], ["ui:pane"]);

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
        registry.Register(PaneKinds.Archive, descriptor => new ArchivePaneViewModel(descriptor));
        registry.RegisterView<ArchivePaneViewModel>(ArchivePaneViews.Book);
    }
}
