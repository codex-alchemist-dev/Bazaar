using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Hive.Grants;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Hive.Panes;

/// <summary>Registers the Hive pane (<see cref="PaneKinds.Hive"/>). The grant actions come from the head's context, if any.</summary>
public sealed class HivePaneModule : IPaneModule, IClientModule
{
    public string Id => PaneKinds.Hive;

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(HivePaneModule), PaneKinds.Hive, [PaneKinds.Hive], ["ui:pane"]);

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
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        var actions = context.Get<IHiveGrantActions>();
        registry.Register(PaneKinds.Hive, descriptor => new HivePaneViewModel(descriptor, actions));
        registry.RegisterView<HivePaneViewModel>(HivePaneViews.Hive);
    }
}
