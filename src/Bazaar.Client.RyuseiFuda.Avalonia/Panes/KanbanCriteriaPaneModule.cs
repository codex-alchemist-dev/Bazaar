using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.RyuseiFuda.Panes;

/// <summary>
/// Registers the acceptance criteria pane (<see cref="PaneKinds.RyuseiCriteria"/>, doc 12 "Acceptance contract and verifier-only pass flags").
/// It is read-only. The wire client comes from the head through <see cref="PaneModuleContext.With{T}"/>; with none, the pane says it is not connected.
/// </summary>
public sealed class KanbanCriteriaPaneModule : IPaneModule, IClientModule
{
    /// <summary>Command id that opens the pane.</summary>
    public const string OpenCommandId = "ryusei.criteria.open";

    /// <summary>The commands this module contributes, with their default mnemonics. No Ctrl chords.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Acceptance criteria", "criteria", ["accept"]),
    ];

    /// <summary>The manifest the host checks at load (doc 41 section 8).</summary>
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(KanbanCriteriaPaneModule), PaneKinds.RyuseiCriteria, [PaneKinds.RyuseiCriteria],
        ["ui:pane", "wire:kanban.read"], Commands.Select(c => c.Id).ToArray());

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

    public string Id => PaneKinds.RyuseiCriteria;

    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        foreach (var command in Commands)
        {
            PaneCommandBindings.Open(context, command.Id, PaneKinds.RyuseiCriteria);
        }

        var client = context.Get<IKanbanCriteriaClient>();
        registry.Register(PaneKinds.RyuseiCriteria, descriptor => new KanbanCriteriaViewModel(descriptor, client));
        registry.RegisterView<KanbanCriteriaViewModel>(RyuseiFudaPaneViews.Criteria);
    }
}
