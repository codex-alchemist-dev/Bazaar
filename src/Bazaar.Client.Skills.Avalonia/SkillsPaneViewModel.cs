using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Skills.Avalonia;

/// <summary>The pane's view model (<see cref="PaneKinds.Skills"/>): a thin wrapper that holds the Skills model, or nothing when the head supplied no port.</summary>
public sealed class SkillsPaneViewModel : IPaneViewModel
{
    /// <summary>What the pane says when the head supplies no server link.</summary>
    public const string NotConnectedText = "Not connected. Managing skills needs a signed-in link to the company server.";

    public SkillsPaneViewModel(PaneDescriptor descriptor, SkillsViewModel? model)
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

    /// <summary>The Skills model, or null when not connected.</summary>
    public SkillsViewModel? Model { get; }
}
