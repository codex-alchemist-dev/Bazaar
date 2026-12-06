using System.ComponentModel;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Mobile;
using Bazaar.Contracts.GitHub;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.PullRequests;

/// <summary>
/// The pull-requests pane's view model (<see cref="PaneKinds.PullRequests"/>). With a client it shows the PR list and, once a row is
/// opened, that PR's summary. Without a client it shows the not-connected state. The pane never merges: its summary is built with
/// merging off and a gate that refuses every merge, so the owner's approval flow is the only way a merge can start.
/// </summary>
public sealed class PullRequestsPaneViewModel : IPaneViewModel, INotifyPropertyChanged
{
    /// <summary>What the pane says when the head supplies no PR client.</summary>
    public const string NotConnectedText = "Not connected. Pull requests load over the signed-in server connection, and none is connected here.";

    /// <summary>The desktop pane's install settings: the merge control stays off, and the folded full diff stays off.</summary>
    private static readonly AndroidSettings _desktopSettings = new() { MergeFromFolded = false, FoldedFullDiff = false };

    private readonly IPullRequestClient? _client;
    private readonly PullRequestListViewModel? _list;
    private PullRequestSummaryViewModel? _summary;

    private readonly IOwnerActionGate _gate;

    public PullRequestsPaneViewModel(PaneDescriptor descriptor, IPullRequestClient? client, IOwnerActionGate? gate = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        _gate = gate ?? MergeRefusingGate.Instance;

        Kind = descriptor.Kind;
        Title = descriptor.Title;
        _client = client;
        if (client is not null)
        {
            _list = new PullRequestListViewModel(client);
            _list.PropertyChanged += (_, _) => Raise();
        }
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <inheritdoc />
    public string Kind { get; }

    /// <inheritdoc />
    public string Title { get; }

    /// <summary>True when the head supplied a PR client.</summary>
    public bool IsConnected => _list is not null;

    /// <summary>The PR list, or null when not connected.</summary>
    public PullRequestListViewModel? List => _list;

    /// <summary>The opened PR's summary, or null until a row is opened.</summary>
    public PullRequestSummaryViewModel? Summary => _summary;

    /// <summary>What the pane says about its state, or empty when the list is shown.</summary>
    public string Notice => IsConnected ? "" : NotConnectedText;

    /// <summary>Loads the first page of open PRs. Does nothing when not connected.</summary>
    public Task RefreshAsync(CancellationToken cancellationToken = default) =>
        _list is null ? Task.CompletedTask : _list.RefreshAsync(cancellationToken: cancellationToken);

    /// <summary>Opens one row: shows its summary at the current head. Does nothing when not connected.</summary>
    public async Task OpenAsync(PrListRow row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (_client is null)
        {
            return;
        }

        var summary = new PullRequestSummaryViewModel(row, _client, _gate, _desktopSettings);
        _summary = summary;
        Raise();
        await summary.LoadAsync(cancellationToken);
        Raise();
    }

    private void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    /// <summary>The gate the desktop pane hands its summaries. It refuses every merge, so no signed approval is ever made here.</summary>
    private sealed class MergeRefusingGate : IOwnerActionGate
    {
        public static MergeRefusingGate Instance { get; } = new();

        public ValueTask<OwnerActionResult> AuthorizeMergeAsync(OwnerMergeIntent intent, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new OwnerActionResult(OwnerActionRefusal.MergeDisabled, null));

        public bool TrySpend(OwnerSignedAction approval) => false;
    }
}
