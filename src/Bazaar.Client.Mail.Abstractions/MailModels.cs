using System.Text.Json.Serialization;

namespace Bazaar.Client.Mail;

// Client-side copies of the pane models in doc 22 (Client mail screens WP12, PROPOSED). The client never references the server projects:
// these records match the documented JSON keys, and enum values travel as names. Every text field is untrusted mail text until a
// view model has cleaned it (MailText). No record has a body field for quarantined mail: the server sends metadata only.

/// <summary>State of one quarantined message. Travels as <c>held</c>, <c>released</c>, <c>purged</c> or <c>reported</c>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QuarantineState>))]
public enum QuarantineState
{
    [JsonStringEnumMemberName("held")]
    Held,

    [JsonStringEnumMemberName("released")]
    Released,

    [JsonStringEnumMemberName("purged")]
    Purged,

    [JsonStringEnumMemberName("reported")]
    Reported,
}

/// <summary>The DNS checks, as the server's <c>DnsCheckKind</c> names them (<c>Spf</c>, <c>Dkim</c> and so on).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MailDnsCheckKind>))]
public enum MailDnsCheckKind
{
    Spf,
    Dkim,
    Dmarc,
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "PTR is the DNS record type; the name is fixed by the server enum (doc 22).")]
    Ptr,
    BulkSender,
}

/// <summary>How a DNS check came out, as the server's <c>DnsCheckStatus</c> names it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MailDnsCheckStatus>))]
public enum MailDnsCheckStatus
{
    Pass,
    Warn,
    Fail,
    NotApplicable,
}

/// <summary>One sender domain and how many held messages it has.</summary>
public sealed record SenderDomainCount(string Domain, int Count);

/// <summary>The daily quarantine counts. <paramref name="Date"/> is the ISO day the digest covers (PROPOSED addition).</summary>
public sealed record QuarantineDigest(
    int Held,
    int Released,
    int Purged,
    int Reported,
    IReadOnlyList<SenderDomainCount> TopSenderDomains,
    string? Date);

/// <summary>One quarantined message as metadata. There is deliberately no body, subject or address here.</summary>
public sealed record QuarantineItem(
    string SenderDomain,
    IReadOnlyList<string> ReasonCodes,
    string AuthResult,
    DateTimeOffset ReceivedAt,
    QuarantineState State);

/// <summary>The quarantine pane model.</summary>
public sealed record QuarantineModel(QuarantineDigest Digest, IReadOnlyList<QuarantineItem> Items);

/// <summary>One mailbox message as plain text. <paramref name="Links"/> are shown, never fetched or opened.</summary>
public sealed record MailboxMessage(string From, string Subject, DateTimeOffset ReceivedAt, string Text, IReadOnlyList<string> Links);

/// <summary>The mailbox pane model.</summary>
public sealed record MailboxModel(IReadOnlyList<MailboxMessage> Messages);

/// <summary>
/// The approval card for a hard-tainted outbound send. <paramref name="ApprovalId"/> links it to the <c>Bazaar.Approvals</c> record
/// (PROPOSED addition); the card itself holds no approve or reject action.
/// </summary>
public sealed record MailApprovalModel(
    string From,
    IReadOnlyList<string> Recipients,
    string Subject,
    string Body,
    string FooterPreview,
    string Reason,
    string? ApprovalId);

/// <summary>One DNS check row.</summary>
public sealed record MailDnsRow(MailDnsCheckKind Kind, MailDnsCheckStatus Status, string Detail, string? Fix);

/// <summary>The DNS pane model.</summary>
public sealed record MailDnsModel(string? Domain, IReadOnlyList<MailDnsRow> Rows);
