using Bazaar.Client.Mail.Panes;
using Bazaar.Client.Panes.Abstractions;

namespace Bazaar.Client.Mail;

/// <summary>The Mail client module: the pane modules a head composes to ship the mail screens (doc 22, WP12, PROPOSED).</summary>
public static class MailPanes
{
    public static IReadOnlyList<IPaneModule> Modules { get; } =
    [
        new MailPaneModule(),
    ];
}
