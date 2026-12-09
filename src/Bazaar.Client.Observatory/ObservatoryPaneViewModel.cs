using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Observatory;

/// <summary>What the pane shows instead of, or above, the sections.</summary>
public enum ObservatoryPaneState
{
    /// <summary>Nothing has been read yet.</summary>
    NotLoaded,

    /// <summary>The sections are showing.</summary>
    Available,

    /// <summary>The server has no Observatory module.</summary>
    ModuleAbsent,

    /// <summary>The server refused this caller.</summary>
    Forbidden,

    /// <summary>The server could not be reached.</summary>
    Unreachable,
}

/// <summary>
/// The Observatory pane (docs/design/23, Client views): usage today, usage by source and by agent, and lane state, laid out exactly as the
/// server's card sends them. The server decides what each section holds, prices the cost and labels estimates; the client only lays it
/// out and says so when a figure is an estimate. Call on the UI thread.
/// </summary>
public sealed class ObservatoryPaneViewModel : IPaneViewModel
{
    /// <summary>Shown under the figures: cost is priced from the server's price table, so it is an estimate and never the provider invoice (doc 23, Usage accounting).</summary>
    public const string CostNote = "Costs are estimates from the server's price table and may differ from the provider invoice. A call with no price is left out of the cost, never counted as zero.";

    private readonly IObservatoryFeed _feed;

    public ObservatoryPaneViewModel(IObservatoryFeed feed, string title = "Observatory")
    {
        _feed = feed ?? throw new ArgumentNullException(nameof(feed));
        Title = title;
    }

    public string Kind => PaneKinds.Observatory;

    public string Title { get; }

    /// <summary>Raised after the sections or the state changed.</summary>
    public event EventHandler? Changed;

    public ObservatoryPaneState State { get; private set; } = ObservatoryPaneState.NotLoaded;

    /// <summary>The sections in the server's order. Empty unless <see cref="State"/> is <see cref="ObservatoryPaneState.Available"/>.</summary>
    public IReadOnlyList<ObservatorySectionView> Sections { get; private set; } = [];

    /// <summary>The line above the sections: that they loaded, or why there are none.</summary>
    public string StatusText => State switch
    {
        ObservatoryPaneState.NotLoaded => "Loading Observatory",
        ObservatoryPaneState.Available => Sections.Count == 0 ? "No usage recorded yet." : $"{Sections.Count} sections",
        ObservatoryPaneState.ModuleAbsent => "This server has no Observatory module.",
        ObservatoryPaneState.Forbidden => "The server refused this account.",
        _ => "The Observatory could not be reached. Try again.",
    };

    /// <summary>Reads the card. Never throws for a server problem; a failed read keeps what is on screen.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await _feed.ReadAsync(cancellationToken).ConfigureAwait(true);
        switch (snapshot.Status)
        {
            case ObservatoryFeedStatus.Available:
                State = ObservatoryPaneState.Available;
                Sections = snapshot.Sections;
                break;
            case ObservatoryFeedStatus.ModuleAbsent:
                State = ObservatoryPaneState.ModuleAbsent;
                Sections = [];
                break;
            case ObservatoryFeedStatus.Forbidden:
                State = ObservatoryPaneState.Forbidden;
                Sections = [];
                break;
            default:
                // Keep any figures already showing; only the line above them changes.
                if (State != ObservatoryPaneState.Available)
                {
                    State = ObservatoryPaneState.Unreachable;
                }

                break;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
