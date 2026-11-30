namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// One address of an IMAP ENVELOPE (RFC 3501 section 7.4.2): personal name, source route, mailbox and host. The values are plain
/// text, already RFC 2047 decoded; the IMAP layer quotes and encodes them for the wire. A group start is <c>Mailbox</c> set with a
/// null <c>Host</c>, and a group end is all four null.
/// </summary>
public sealed record ImapAddress(string? Name, string? Route, string? Mailbox, string? Host);

/// <summary>The fields of an IMAP ENVELOPE. Missing fields are null or an empty list (the wire form is NIL).</summary>
public sealed record ImapEnvelope(
    string? Date,
    string? Subject,
    IReadOnlyList<ImapAddress> From,
    IReadOnlyList<ImapAddress> Sender,
    IReadOnlyList<ImapAddress> ReplyTo,
    IReadOnlyList<ImapAddress> To,
    IReadOnlyList<ImapAddress> Cc,
    IReadOnlyList<ImapAddress> Bcc,
    string? InReplyTo,
    string? MessageId);

/// <summary>A MIME parameter (<c>charset=utf-8</c>) of a body part or its disposition.</summary>
public sealed record ImapParameter(string Name, string Value);

/// <summary>
/// One node of a BODYSTRUCTURE. A multipart has <see cref="Children"/> and a <see cref="Type"/> of <c>MULTIPART</c>; a leaf has
/// none. <see cref="Lines"/> is set for text parts and for message/rfc822 (whose <see cref="Envelope"/> and <see cref="Body"/> are
/// those of the encapsulated message).
/// </summary>
public sealed record ImapBodyPart(
    string Type,
    string Subtype,
    IReadOnlyList<ImapParameter> Parameters,
    string? Id,
    string? Description,
    string? Encoding,
    long Size,
    long? Lines,
    ImapEnvelope? Envelope,
    ImapBodyPart? Body,
    IReadOnlyList<ImapBodyPart> Children,
    string? Disposition,
    IReadOnlyList<ImapParameter> DispositionParameters);

/// <summary>What the IMAP layer needs to answer ENVELOPE and BODYSTRUCTURE for one message.</summary>
public sealed record ImapMessageStructure(ImapEnvelope Envelope, ImapBodyPart Body);

/// <summary>
/// Reads the envelope and the MIME structure of one raw message (doc 22, IMAP as built). The MIME library sits behind this seam in
/// a provider project (Bazaar.Server.Mail.MimeKit), so the built-in server references none. Implementations enforce the mail parse
/// limits (size, depth, part count) and must treat the message as hostile: no I/O, no content trusted. A message that cannot be
/// read, or that trips a limit, returns null; the IMAP layer then answers a safe minimal structure. It must not throw.
/// </summary>
public interface IImapMessageStructureReader
{
    /// <summary>The structure, or null when the message is malformed or over a limit.</summary>
    ImapMessageStructure? Read(ReadOnlyMemory<byte> raw);
}
