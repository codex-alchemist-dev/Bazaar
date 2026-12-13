using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Org;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.MemoryInbox.Avalonia;

/// <summary>
/// Registers the Memory inbox pane (<see cref="PaneKinds.MemoryInbox"/>, docs/design/08-memory-system.md section 7.7, PROPOSED) and its palette
/// command. The head hands an <see cref="IMemoryInboxPort"/> through <see cref="PaneModuleContext.With{T}"/>; an <see cref="IOrgSnapshotSource"/> is
/// optional. Without the port the pane shows its not-connected state.
/// </summary>
public sealed class MemoryInboxPaneModule : IPaneModule, IClientModule
{
    /// <summary>Command id that opens the pane.</summary>
    public const string OpenCommandId = "nav.memory_inbox";

    /// <summary>The palette commands this module contributes.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Memory inbox: review proposed notes and erase memory", "memory"),
    ];

    /// <inheritdoc />
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(MemoryInboxPaneModule),
        PaneKinds.MemoryInbox,
        [PaneKinds.MemoryInbox],
        ["ui:pane"],
        Commands.Select(c => c.Id).ToArray());

    /// <inheritdoc />
    public string Id => PaneKinds.MemoryInbox;

    /// <inheritdoc />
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

    /// <inheritdoc />
    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.MemoryInbox);
        var port = context.Get<IMemoryInboxPort>();
        var org = context.Get<IOrgSnapshotSource>();
        registry.Register(PaneKinds.MemoryInbox, descriptor => new MemoryInboxPaneViewModel(descriptor, port is null ? null : new MemoryInboxViewModel(port, org)));
        registry.RegisterView<MemoryInboxPaneViewModel>(MemoryInboxPaneView.Create);
    }
}

/// <summary>Hands the Memory inbox pane its server link over the head's endpoint.</summary>
public static class MemoryInboxPaneComposition
{
    /// <summary>Hands the pane its server link: the inbox routes and the org snapshot, both on the signed-in endpoint.</summary>
    public static PaneModuleContext WithMemoryInbox(this PaneModuleContext context, ServerEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(endpoint);
        var org = context.Get<IOrgSnapshotSource>() ?? HttpOrgSource.Create(endpoint);
        return context
            .With<IMemoryInboxPort>(HttpMemoryInboxClient.Create(endpoint))
            .With<IOrgSnapshotSource>(org);
    }
}
