using Bazaar.Client.Abstractions.Panes;

namespace Bazaar.Client.Mail;

/// <summary>
/// What every mail pane view model offers its view. All text is already cleaned: no control characters, no length past its cap,
/// and nothing a view may treat as markup. A pane exposes no command: release, report and send approvals go through the
/// approval path (doc 22), never from a mail pane.
/// </summary>
public interface IMailPaneViewModel : IPaneViewModel
{
    /// <summary>True when the model holds nothing to show, so the view shows <see cref="EmptyText"/>.</summary>
    bool IsEmpty { get; }

    /// <summary>The words shown for an empty pane. For a head without the server mail module, the pane is empty and disabled.</summary>
    string EmptyText { get; }
}
