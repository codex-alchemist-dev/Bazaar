using System.ComponentModel;
using System.Net.Http;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.TalentPool.Avalonia;

/// <summary>
/// The Talent Pool pane's view model (<see cref="PaneKinds.TalentPool"/>). With a source and a gate it lists the template versions
/// waiting for the owner's approval, as <see cref="ToolGrantCardViewModel"/> cards. Without them it shows the not-connected state.
/// It approves nothing by itself: each card's Approve goes through the gate.
/// </summary>
public sealed class TalentPoolPaneViewModel : IPaneViewModel, INotifyPropertyChanged
{
    /// <summary>What the pane says when the head supplies no source or no gate.</summary>
    public const string NotConnectedText = "Not connected. Tool grants wait for a fresh biometric approval on this device, and none is connected here.";

    /// <summary>What the pane says when the server lists no grant waiting for the owner.</summary>
    public const string EmptyText = "No tool grants are waiting for your approval.";

    /// <summary>What the pane says when the server cannot be reached to list the grants.</summary>
    public const string ListFailedText = "The server could not list the tool grants. Nothing was approved.";

    private readonly IPendingToolGrantSource? _source;
    private readonly ToolGrantGate? _gate;
    private List<ToolGrantCardViewModel> _cards = [];
    private string _notice;

    public TalentPoolPaneViewModel(PaneDescriptor descriptor, IPendingToolGrantSource? source, ToolGrantGate? gate)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        Kind = descriptor.Kind;
        Title = descriptor.Title;
        _source = source;
        _gate = gate;
        IsConnected = source is not null && gate is not null;
        _notice = IsConnected ? "" : NotConnectedText;
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <inheritdoc />
    public string Kind { get; }

    /// <inheritdoc />
    public string Title { get; }

    /// <summary>True when the head supplied both the source and the gate.</summary>
    public bool IsConnected { get; }

    /// <summary>The cards waiting for the owner, after <see cref="LoadAsync"/>.</summary>
    public IReadOnlyList<ToolGrantCardViewModel> Cards => _cards;

    /// <summary>What the pane says about its state, or empty when there is nothing to say.</summary>
    public string Notice => _notice;

    /// <summary>Lists the waiting grants. A failed list sets <see cref="Notice"/> and leaves no cards.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (_source is null || _gate is null)
        {
            return;
        }

        try
        {
            var pending = await _source.ListPendingAsync(cancellationToken);
            _cards = pending.Select(card => new ToolGrantCardViewModel(_gate, card)).ToList();
            _notice = _cards.Count == 0 ? EmptyText : "";
        }
        catch (HttpRequestException)
        {
            _cards = [];
            _notice = ListFailedText;
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
