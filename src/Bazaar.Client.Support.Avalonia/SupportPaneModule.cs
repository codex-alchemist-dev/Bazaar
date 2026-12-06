using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Support;

/// <summary>
/// Registers the Support panes (docs/design/77 section 11.1): my tickets (<c>sup</c>), report a problem (<c>supn</c>) and the staff queue
/// (<c>supq</c>). The module is optional, so it is off unless the head enables it. A head hands in an <see cref="ISupportPort"/>, an
/// <see cref="IOpenIncidentSource"/> and an <see cref="ICurrentLinkSource"/> through <c>PaneModuleContext.With</c>; without a port the pane
/// says it is not connected and sends nothing.
/// </summary>
public sealed class SupportPaneModule : IPaneModule, IClientModule
{
    /// <summary>Optional module: a head lists it only when the company's module list names it.</summary>
    public const bool EnabledByDefault = false;

    public const string OpenCommandId = "nav.support";
    public const string ReportCommandId = "nav.support.report";
    public const string QueueCommandId = "nav.support.queue";

    /// <summary>The commands this module contributes, with the mnemonics proposed in doc 77 section 11.1.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Support", "sup"),
        new(ReportCommandId, "Report a problem", "supn"),
        new(QueueCommandId, "Support queue", "supq"),
    ];

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(SupportPaneModule),
        PaneKinds.Support,
        [PaneKinds.Support, PaneKinds.SupportReport, PaneKinds.SupportQueue],
        ["ui:pane"],
        Commands.Select(c => c.Id).ToArray(),
        enabledByDefault: EnabledByDefault);

    public string Id => PaneKinds.Support;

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

        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.Support);
        PaneCommandBindings.Open(context, ReportCommandId, PaneKinds.SupportReport);
        PaneCommandBindings.Open(context, QueueCommandId, PaneKinds.SupportQueue);

        var port = context.Get<ISupportPort>();
        var incidents = context.Get<IOpenIncidentSource>();
        var links = context.Get<ICurrentLinkSource>();
        var time = context.Get<TimeProvider>();
        registry.Register(PaneKinds.Support, d => Build(d, SupportSection.MyTickets));
        registry.Register(PaneKinds.SupportReport, d => Build(d, SupportSection.Report));
        registry.Register(PaneKinds.SupportQueue, d => Build(d, SupportSection.Queue));
        registry.RegisterView<SupportPaneViewModel>(SupportPaneView.Create);

        SupportPaneViewModel Build(PaneDescriptor descriptor, SupportSection section) =>
            new(port, incidents, links, time, section, string.IsNullOrWhiteSpace(descriptor.Title) ? null : descriptor.Title);
    }
}
