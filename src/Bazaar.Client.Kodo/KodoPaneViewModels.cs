using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Kodo;

/// <summary>
/// The Kodo pane texts that do not come from a view model. A head that has no Kodo source shows <see cref="NotConnected"/> in
/// place of the view, so the pane is visibly unavailable rather than empty.
/// </summary>
public static class KodoPaneText
{
    /// <summary>Shown by a Kodo pane whose model the head did not supply.</summary>
    public const string NotConnected = "Kodo is not connected on this head yet.";
}

/// <summary>
/// The Kodo Status pane (<see cref="PaneKinds.KodoStatus"/>). It wraps <see cref="KodoStatusPaneViewModel"/>, which the head owns
/// and feeds. With no model it reports <see cref="UnavailableText"/> and the pane shows that instead of a score.
/// </summary>
public sealed class KodoStatusPane(KodoStatusPaneViewModel? model) : IPaneViewModel
{
    /// <inheritdoc />
    public string Kind => PaneKinds.KodoStatus;

    /// <inheritdoc />
    public string Title => "Kodo status";

    /// <summary>The Status view model, or null when the head supplied none.</summary>
    public KodoStatusPaneViewModel? Model { get; } = model;

    /// <summary>What the pane shows instead of the view, or null when <see cref="Model"/> is set.</summary>
    public string? UnavailableText => Model is null ? KodoPaneText.NotConnected : null;

    /// <summary>The server's last answer to a control the viewer asked for, in plain words, or null before any.</summary>
    public string? ControlOutcome { get; set; }

    /// <summary>Raised on the UI thread when <see cref="ControlOutcome"/> changes.</summary>
    public event EventHandler? OutcomeChanged;

    /// <summary>Tells the view the outcome changed.</summary>
    public void RaiseOutcomeChanged() => OutcomeChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// The Kodo Fleet pane (<see cref="PaneKinds.KodoFleet"/>). It wraps <see cref="KodoFleetPaneViewModel"/>, which the head owns and
/// feeds with the device list. With no model it reports <see cref="UnavailableText"/>.
/// </summary>
public sealed class KodoFleetPane(KodoFleetPaneViewModel? model) : IPaneViewModel
{
    /// <inheritdoc />
    public string Kind => PaneKinds.KodoFleet;

    /// <inheritdoc />
    public string Title => "Kodo fleet";

    /// <summary>The Fleet view model, or null when the head supplied none.</summary>
    public KodoFleetPaneViewModel? Model { get; } = model;

    /// <summary>What the pane shows instead of the view, or null when <see cref="Model"/> is set.</summary>
    public string? UnavailableText => Model is null ? KodoPaneText.NotConnected : null;
}
