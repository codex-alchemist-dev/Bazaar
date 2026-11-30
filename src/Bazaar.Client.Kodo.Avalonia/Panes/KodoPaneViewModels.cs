using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Kodo.Panes;

/// <summary>The Kodo Status pane (<see cref="PaneKinds.KodoStatus"/>): hosts the Status view model so the pager can show it.</summary>
public sealed class KodoStatusPane(KodoStatusPaneViewModel model) : IPaneViewModel
{
    public string Kind => PaneKinds.KodoStatus;

    public string Title => "Kodo status";

    /// <summary>The view model the Status view draws.</summary>
    public KodoStatusPaneViewModel Model { get; } = model ?? throw new ArgumentNullException(nameof(model));

    /// <summary>The server's last answer to a control the viewer asked for, in plain words, or null before any.</summary>
    public string? ControlOutcome { get; set; }

    /// <summary>Raised on the UI thread when <see cref="ControlOutcome"/> changes.</summary>
    public event EventHandler? OutcomeChanged;

    internal void RaiseOutcomeChanged() => OutcomeChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>The Kodo Fleet pane (<see cref="PaneKinds.KodoFleet"/>): hosts the Fleet view model so the pager can show it.</summary>
public sealed class KodoFleetPane(KodoFleetPaneViewModel model) : IPaneViewModel
{
    public string Kind => PaneKinds.KodoFleet;

    public string Title => "Kodo fleet";

    /// <summary>The view model the Fleet view draws.</summary>
    public KodoFleetPaneViewModel Model { get; } = model ?? throw new ArgumentNullException(nameof(model));
}
