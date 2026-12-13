using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.MemoryInbox.Avalonia;

/// <summary>The pane's view model (<see cref="PaneKinds.MemoryInbox"/>): a thin wrapper that holds the inbox model, or nothing when the head supplied no port.</summary>
public sealed class MemoryInboxPaneViewModel : IPaneViewModel
{
    /// <summary>What the pane says when the head supplies no server link.</summary>
    public const string NotConnectedText = "Not connected. Reviewing memory needs a signed-in link to the company server.";

    public MemoryInboxPaneViewModel(PaneDescriptor descriptor, MemoryInboxViewModel? model)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Kind = descriptor.Kind;
        Title = descriptor.Title;
        Model = model;
    }

    /// <inheritdoc />
    public string Kind { get; }

    /// <inheritdoc />
    public string Title { get; }

    /// <summary>The inbox model, or null when not connected.</summary>
    public MemoryInboxViewModel? Model { get; }
}
