using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.RyuseiFuda.Panes;

/// <summary>
/// Registers the owner board commands pane (<see cref="PaneKinds.RyuseiBoardCommands"/>, doc 12). The wire client comes from
/// the head through <see cref="PaneModuleContext.With{T}"/>; with none, the commands report that they are not connected.
/// </summary>
public sealed class KanbanBoardCommandsPaneModule : IPaneModule, IClientModule
{
    /// <summary>Command id that opens the pane to create a board.</summary>
    public const string CreateCommandId = "ryusei.board.create";

    /// <summary>Command id that opens the pane to pin a GC message as a card.</summary>
    public const string PinCommandId = "ryusei.board.pin";

    /// <summary>Command id that opens the pane to add or remove a dependency edge.</summary>
    public const string EdgeCommandId = "ryusei.board.edge";

    /// <summary>The commands this module contributes, with their default mnemonics. No Ctrl chords.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(CreateCommandId, "Create board", "boardnew", ["mkboard"]),
        new(PinCommandId, "Pin card to board", "boardpin", ["pincard"]),
        new(EdgeCommandId, "Board dependency edge", "boardedge", ["blocks"]),
    ];

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(KanbanBoardCommandsPaneModule), PaneKinds.RyuseiBoardCommands, [PaneKinds.RyuseiBoardCommands],
        ["ui:pane", "wire:kanban.read", "wire:kanban.write"], Commands.Select(c => c.Id).ToArray());

    /// <summary>Records the pane kinds and commands this module registers, as its manifest declares them.</summary>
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

    public string Id => PaneKinds.RyuseiBoardCommands;

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        foreach (var command in Commands)
        {
            PaneCommandBindings.Open(context, command.Id, PaneKinds.RyuseiBoardCommands);
        }

        var client = context.Get<IKanbanBoardCommandClient>();
        var refresh = context.Get<PaneRefresh>();
        registry.Register(PaneKinds.RyuseiBoardCommands, descriptor =>
        {
            var viewModel = new KanbanBoardCommandsViewModel(descriptor, client);
            // A command the server applied shows in the open board without reopening it: the board pane re-reads its snapshot.
            if (refresh is not null)
            {
                viewModel.Applied += (_, _) => _ = refresh.RefreshAsync(PaneKinds.Kanban);
            }

            return viewModel;
        });
        registry.RegisterView<KanbanBoardCommandsViewModel>(RyuseiFudaPaneViews.BoardCommands);
    }
}
