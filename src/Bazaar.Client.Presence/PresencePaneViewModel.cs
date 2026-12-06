using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Presence.Abstractions;
using Bazaar.Contracts.Panes;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Presence;

/// <summary>
/// The Presence pane (<see cref="PaneKinds.Presence"/>): one row per agent with the presence the server derived (docs/design/23,
/// Client views). It reads the held rows through <see cref="IAgentPresenceView"/>. With no view the pane reports
/// <see cref="NotConnected"/>, so a missing source never reads as "no agents". No head attaches a receiver yet.
/// </summary>
public sealed class PresencePaneViewModel : IPaneViewModel, IDisposable
{
    /// <summary>Shown when the head supplied no presence source.</summary>
    public const string NotConnected = "Presence is not connected on this head yet.";

    /// <summary>Shown when the source is connected but no agent has reported.</summary>
    public const string NoAgents = "No agents have reported presence yet.";

    /// <param name="view">The held presence rows, or null when the head has no source.</param>
    public PresencePaneViewModel(IAgentPresenceView? view)
    {
        View = view;
        if (View is not null)
        {
            View.Changed += OnViewChanged;
        }
    }

    /// <summary>
    /// Raised after the source changed a row. It may come from a timer or network thread, so a view marshals to its UI thread.
    /// </summary>
    public event EventHandler? Changed;

    /// <inheritdoc />
    public string Kind => PaneKinds.Presence;

    /// <inheritdoc />
    public string Title => "Presence";

    /// <summary>The presence source, or null when the head supplied none.</summary>
    public IAgentPresenceView? View { get; }

    /// <summary>The text to show instead of the rows, or null when rows are shown.</summary>
    public string? StatusText => View is null ? NotConnected : View.All.Count == 0 ? NoAgents : null;

    /// <summary>The rows to show, ordered by agent id. Empty when there is no source.</summary>
    public IReadOnlyList<WirePresenceRow> Rows => View is null ? [] : View.All;

    /// <summary>Stops listening to the source. Called when the pane's model is discarded.</summary>
    public void Dispose()
    {
        if (View is not null)
        {
            View.Changed -= OnViewChanged;
        }
    }

    private void OnViewChanged(Guid agentId) => Changed?.Invoke(this, EventArgs.Empty);
}
