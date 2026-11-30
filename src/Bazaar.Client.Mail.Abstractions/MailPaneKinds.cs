using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Mail;

/// <summary>The pane kinds of the Mail client module (doc 22, Client mail screens WP12, PROPOSED). Each equals the constant in <see cref="PaneKinds"/>.</summary>
public static class MailPaneKinds
{
    public const string Quarantine = PaneKinds.MailQuarantine;

    public const string Mailbox = PaneKinds.MailMailbox;

    public const string Approval = PaneKinds.MailApproval;

    public const string Dns = PaneKinds.MailDns;

    /// <summary>Every kind the module registers, in registration order.</summary>
    public static IReadOnlyList<string> All { get; } = [Quarantine, Mailbox, Approval, Dns];
}
