using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Gc;

/// <summary>
/// The GC pane (pane id <c>bazaar.gc</c>). Wraps the group chat view. The chat comes from a live session when
/// the head has one; with none, the pane shows its empty state and makes no server calls.
/// </summary>
public sealed class GcPaneViewModel : IPaneViewModel
{
    /// <summary>Pane id of the GC pane. Kept here until <c>PaneKinds</c> in Bazaar.Contracts takes it.</summary>
    public const string PaneKind = "bazaar.gc";

    /// <summary>Heading used when the descriptor carries no title.</summary>
    public const string DefaultTitle = "GCs";

    /// <param name="descriptor">The pane descriptor. Its model is not read: the chat comes from the head, not the server.</param>
    /// <param name="chat">The group chat the head started, or null when none is running.</param>
    /// <param name="list">The GC list shown while no chat is open, or null when the head offers none.</param>
    public GcPaneViewModel(PaneDescriptor descriptor, IChatViewModel? chat = null, GcListViewModel? list = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        Kind = descriptor.Kind;
        Title = string.IsNullOrWhiteSpace(descriptor.Title) ? DefaultTitle : descriptor.Title;
        Initial = chat;
        List = list;
    }

    public string Kind { get; }

    public string Title { get; }

    /// <summary>The chat the pane shows: the one the person opened from the list, else the one the head started. Null when neither exists.</summary>
    public IChatViewModel? Chat => List?.CurrentChat ?? Initial;

    /// <summary>The chat the head started with, if any.</summary>
    public IChatViewModel? Initial { get; }

    /// <summary>The GC list, or null when the head offers none.</summary>
    public GcListViewModel? List { get; }
}
