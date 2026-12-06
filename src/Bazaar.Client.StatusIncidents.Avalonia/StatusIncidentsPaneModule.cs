using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.StatusIncidents;

/// <summary>
/// Registers the Status incidents panes (docs/design/77 section 11.2): the overview (<c>stat</c>) and the publish view (<c>statp</c>). The
/// module is optional, so it is off unless the head enables it. A head hands in an <see cref="IStatusIncidentsPort"/> through
/// <c>PaneModuleContext.With</c>; without one the pane says it is not connected and publishes nothing.
/// </summary>
public sealed class StatusIncidentsPaneModule : IPaneModule, IClientModule
{
    /// <summary>Optional module: a head lists it only when the company's module list names it.</summary>
    public const bool EnabledByDefault = false;

    public const string OpenCommandId = "nav.status-incidents";
    public const string PublishCommandId = "nav.status-incidents.publish";

    /// <summary>The commands this module contributes, with the mnemonics proposed in doc 77 section 11.2.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Status incidents", "stat"),
        new(PublishCommandId, "Publish a status update", "statp"),
    ];

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(StatusIncidentsPaneModule),
        PaneKinds.StatusIncidents,
        [PaneKinds.StatusIncidents, PaneKinds.StatusPublish],
        ["ui:pane"],
        Commands.Select(c => c.Id).ToArray(),
        enabledByDefault: EnabledByDefault);

    public string Id => PaneKinds.StatusIncidents;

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

        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.StatusIncidents);
        PaneCommandBindings.Open(context, PublishCommandId, PaneKinds.StatusPublish);

        var port = context.Get<IStatusIncidentsPort>();
        var time = context.Get<TimeProvider>();
        registry.Register(PaneKinds.StatusIncidents, d => new StatusIncidentsPaneViewModel(port, time, false, TitleOf(d)));
        registry.Register(PaneKinds.StatusPublish, d => new StatusIncidentsPaneViewModel(port, time, true, TitleOf(d)));
        registry.RegisterView<StatusIncidentsPaneViewModel>(StatusIncidentsPaneView.Create);
    }

    private static string? TitleOf(PaneDescriptor descriptor) => string.IsNullOrWhiteSpace(descriptor.Title) ? null : descriptor.Title;
}
