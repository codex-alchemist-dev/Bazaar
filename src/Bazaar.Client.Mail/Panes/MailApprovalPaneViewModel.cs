using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Mail.Panes;

/// <summary>
/// The approval card for a hard-tainted outbound send (doc 22, Client mail screens WP12, PROPOSED): the server-set From, the
/// recipients, the subject, the text body, the footer preview and the reason. Model: <c>{ from, recipients, subject, body,
/// footerPreview, reason, approvalId? }</c>. The card shows what will be sent; it holds no approve or reject command, because the
/// owner signs through <c>Bazaar.Approvals</c> (docs 15 and 48), and <see cref="ApprovalId"/> (PROPOSED) names that record.
/// Malformed data raises <see cref="PaneModelException"/>.
/// </summary>
public sealed class MailApprovalPaneViewModel : IMailPaneViewModel
{
    public MailApprovalPaneViewModel(PaneDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Kind = descriptor.Kind;
        Title = "Mail send approval";

        var model = MailModelReader.ReadApproval(descriptor.Model);
        From = MailText.Clean(model.From, MailText.MaxAddress);
        Recipients = model.Recipients.Take(MailText.MaxRecipients).Select(r => MailText.Clean(r, MailText.MaxAddress)).ToArray();
        HiddenRecipientCount = Math.Max(0, model.Recipients.Count - MailText.MaxRecipients);
        var subject = MailText.Clean(model.Subject, MailText.MaxSubject);
        Subject = subject.Length == 0 ? "(no subject)" : subject;
        Body = MailText.Clean(model.Body, MailText.MaxBody, multiline: true);
        FooterPreview = MailText.Clean(model.FooterPreview, MailText.MaxDetail, multiline: true);
        Reason = MailText.Clean(model.Reason, MailText.MaxDetail);
        ApprovalId = model.ApprovalId is null ? null : MailText.Clean(model.ApprovalId, MailText.MaxToken);
    }

    public string Kind { get; }

    public string Title { get; }

    public string From { get; }

    public IReadOnlyList<string> Recipients { get; }

    /// <summary>Recipients past the cap that are not shown.</summary>
    public int HiddenRecipientCount { get; }

    public string Subject { get; }

    public string Body { get; }

    public string FooterPreview { get; }

    /// <summary>Why this send needs the owner's approval.</summary>
    public string Reason { get; }

    /// <summary>The <c>Bazaar.Approvals</c> record this card belongs to (PROPOSED), or null when the server sent none.</summary>
    public string? ApprovalId { get; }

    public bool IsEmpty => false;

    public string EmptyText => "No send is waiting for approval.";
}
