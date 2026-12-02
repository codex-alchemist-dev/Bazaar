using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Council;

/// <summary>
/// The Council pane (<see cref="PaneKinds.Council"/>): the owner's escalated votes awaiting a decision (docs/design/10, Escalation).
/// The head passes the list it read from <see cref="ICouncilEscalationClient"/>. With no list the pane reports
/// <see cref="NotConnected"/>, so it never reads as "nothing waiting" when the source is missing. The escalation routes are
/// PROPOSED in docs/design/10, so no head supplies a list yet.
/// </summary>
public sealed class CouncilPaneViewModel : IPaneViewModel
{
    /// <summary>Shown when the head supplied no escalation list.</summary>
    public const string NotConnected = "Council escalations are not connected on this head yet.";

    /// <summary>Shown when the list is empty.</summary>
    public const string NothingWaiting = "No escalations are waiting for you.";

    /// <param name="escalations">The escalations the head read, or null when the head has no source.</param>
    public CouncilPaneViewModel(IReadOnlyList<EscalationCard>? escalations)
    {
        Escalations = escalations;
    }

    /// <inheritdoc />
    public string Kind => PaneKinds.Council;

    /// <inheritdoc />
    public string Title => "Council";

    /// <summary>The escalations the head supplied, or null when it supplied none.</summary>
    public IReadOnlyList<EscalationCard>? Escalations { get; }

    /// <summary>The text to show above the list, or null when the list is shown.</summary>
    public string? StatusText => Escalations switch
    {
        null => NotConnected,
        { Count: 0 } => NothingWaiting,
        _ => null,
    };

    /// <summary>One line per escalation: the subject, the option count and the deadline. Empty when there is no list.</summary>
    public IReadOnlyList<string> Lines =>
        Escalations is null
            ? []
            : Escalations.Select(card => $"{card.Subject}: {card.Options.Length} options, decide by {card.DeadlineAt:u}").ToList();
}
