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

/// <summary>A byte range of a raw message: <see cref="Offset"/> from its first byte, <see cref="Length"/> bytes.</summary>
public readonly record struct ImapByteRange(int Offset, int Length);

/// <summary>
/// Where the pieces of one numbered MIME part sit in the raw message bytes (RFC 3501 section 6.4.5). <see cref="Mime"/> is the part's
/// own header block with its blank line (BODY[n.MIME]); <see cref="Body"/> is everything after it, exactly as stored and still
/// transfer encoded (BODY[n]). For a message/rfc822 part, <see cref="Header"/> is the header block of the encapsulated message
/// (BODY[n.HEADER], blank line included) and <see cref="Text"/> its body (BODY[n.TEXT]); both are null for any other part.
/// </summary>
public sealed record ImapPartRanges(ImapByteRange Mime, ImapByteRange Body, ImapByteRange? Header, ImapByteRange? Text);

/// <summary>
/// The numbered parts of one message, keyed by dotted part number (<c>1</c>, <c>2.1</c>, <c>2.1.3</c>). The numbering is the one of
/// BODYSTRUCTURE: a multipart numbers its children, the body of a message/rfc822 part numbers like a top-level body (a multipart
/// body numbers its children, any other body is part 1), and the whole message is numbered like such a body.
/// </summary>
public sealed record ImapPartMap(IReadOnlyDictionary<string, ImapPartRanges> Parts);

/// <summary>
/// Locates the numbered parts of one raw message so the IMAP layer can serve BODY[n], BODY[n.MIME], BODY[n.HEADER] and BODY[n.TEXT]
/// without a MIME library (doc 22, IMAP as built). It is a sibling of <see cref="IImapMessageStructureReader"/> with the same
/// rules: it enforces the mail parse limits, treats the message as hostile, does no I/O, returns null for a message it cannot read
/// or that trips a limit, and must not throw. Ranges must lie inside the given bytes; the IMAP layer checks that again.
/// </summary>
public interface IImapMessagePartReader
{
    /// <summary>The part map, or null when the message is malformed or over a limit.</summary>
    ImapPartMap? Read(ReadOnlyMemory<byte> raw);
}
