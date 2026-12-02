using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Mail.Panes;

/// <summary>
/// The mailbox pane (doc 22, Client mail screens WP12, PROPOSED): the Bazaar-managed mailbox as plain text. HTML never
/// renders, remote images never load, and a link is shown with its real host and full address as plain text; nothing is fetched or
/// opened from the pane. Model: <c>{ "messages": [ { from, subject, receivedAt, text, links?: [url] } ] }</c>. All of it is
/// untrusted mail text and is cleaned here. Malformed data raises <see cref="PaneModelException"/>.
/// </summary>
public sealed class MailboxPaneViewModel : IMailPaneViewModel
{
    public MailboxPaneViewModel(PaneDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Kind = descriptor.Kind;
        Title = "Mailbox";

        var model = MailModelReader.ReadMailbox(descriptor.Model);
        Messages = model.Messages.Take(MailText.MaxMessages).Select(ToRow).ToArray();
        HiddenMessageCount = Math.Max(0, model.Messages.Count - MailText.MaxMessages);
    }

    public string Kind { get; }

    public string Title { get; }

    public IReadOnlyList<MailboxMessageRow> Messages { get; }

    /// <summary>Messages past the list cap that are not shown.</summary>
    public int HiddenMessageCount { get; }

    public bool IsEmpty => Messages.Count == 0;

    public string EmptyText => "No mail.";

    private static MailboxMessageRow ToRow(MailboxMessage message)
    {
        var subject = MailText.Clean(message.Subject, MailText.MaxSubject);
        return new MailboxMessageRow(
            MailText.Clean(message.From, MailText.MaxAddress),
            subject.Length == 0 ? "(no subject)" : subject,
            MailText.Time(message.ReceivedAt),
            MailText.Clean(message.Text, MailText.MaxBody, multiline: true),
            message.Links.Take(MailText.MaxLinksPerMessage).Select(MailLinkDisplay.Create).ToArray(),
            Math.Max(0, message.Links.Count - MailText.MaxLinksPerMessage));
    }
}

/// <summary>One message, cleaned. <see cref="Text"/> is for a plain text control only.</summary>
public sealed record MailboxMessageRow(
    string From,
    string Subject,
    string ReceivedAt,
    string Text,
    IReadOnlyList<MailLinkDisplay> Links,
    int HiddenLinkCount);
