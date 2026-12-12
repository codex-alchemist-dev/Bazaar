using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.CompanyGrowth.Avalonia;

/// <summary>The pane's view model (<see cref="PaneKinds.CompanyGrowth"/>): a thin wrapper that holds the forms, or nothing when the head supplied no port.</summary>
public sealed class CompanyGrowthPaneViewModel : IPaneViewModel
{
    /// <summary>What the pane says when the head supplies no server link.</summary>
    public const string NotConnectedText = "Not connected. Adding an agent or a chat needs a signed-in link to the company server.";

    public CompanyGrowthPaneViewModel(PaneDescriptor descriptor, CompanyGrowthViewModel? model)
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

    /// <summary>The forms, or null when not connected.</summary>
    public CompanyGrowthViewModel? Model { get; }
}
