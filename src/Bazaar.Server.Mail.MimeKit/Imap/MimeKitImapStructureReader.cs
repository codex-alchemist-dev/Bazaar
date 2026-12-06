using System.Globalization;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Mail.Parsing;
using MimeKit;

namespace Bazaar.Server.Mail.MimeKit.Imap;

/// <summary>
/// MimeKit implementation of <see cref="IImapMessageStructureReader"/>: the envelope and the MIME tree of one message for the built-in
/// IMAP server. It uses the same <see cref="MailLimits"/> as the inbound parser (message size, nesting depth, part count). A message
/// that is malformed or over a limit returns null, and the IMAP layer answers its safe minimal structure; nothing here throws.
/// Part sizes are the size of the part as stored (transfer encoded); a message/rfc822 part is measured on the re-serialised inner
/// message, so its size is close to, not always equal to, the stored bytes.
/// </summary>
public sealed class MimeKitImapStructureReader(MailLimits limits) : IImapMessageStructureReader
{
    private static readonly IdnMapping _idn = new();

    public MimeKitImapStructureReader() : this(MailLimits.Defaults) { }

    /// <inheritdoc />
    public ImapMessageStructure? Read(ReadOnlyMemory<byte> raw)
    {
        try
        {
            limits.Validate();
            if (raw.Length > limits.MaxMessageBytes)
            {
                return null;
            }

            var options = ParserOptions.Default.Clone();
            options.MaxMimeDepth = limits.MaxDepth;
            options.AddressParserComplianceMode = RfcComplianceMode.Loose;
            options.ParameterComplianceMode = RfcComplianceMode.Loose;

            using var stream = new MemoryStream(raw.ToArray(), writable: false);
            var message = MimeMessage.Load(options, stream, MimeContentStorage.Source);
            var budget = new Budget(limits.MaxParts);
            var body = message.Body is null ? EmptyText() : Walk(message.Body, 1, budget);
            return new ImapMessageStructure(BuildEnvelope(message), body);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Malformed input, a tripped limit or a library fault: the caller answers the minimal structure.
            return null;
        }
    }

    private ImapBodyPart Walk(MimeEntity entity, int depth, Budget budget)
    {
        if (depth > limits.MaxDepth || ++budget.Parts > budget.Max)
        {
            throw new InvalidDataException("MIME structure over the limits.");
        }

        var type = entity.ContentType.MediaType.ToUpperInvariant();
        var subtype = entity.ContentType.MediaSubtype.ToUpperInvariant();
        var parameters = Parameters(entity.ContentType.Parameters);
        var disposition = entity.ContentDisposition?.Disposition;
        var dispositionParameters = entity.ContentDisposition is { } d ? Parameters(d.Parameters) : [];
        var id = entity.Headers[HeaderId.ContentId]?.Trim();
        var description = entity.Headers[HeaderId.ContentDescription]?.Trim();

        switch (entity)
        {
            case Multipart multipart:
                var children = new List<ImapBodyPart>();
                foreach (var child in multipart)
                {
                    children.Add(Walk(child, depth + 1, budget));
                }

                return new ImapBodyPart("MULTIPART", subtype, parameters, null, null, null, 0, null, null, null, children, disposition, dispositionParameters);

            case MessagePart { Message: { } inner }:
                using (var buffer = new MemoryStream())
                {
                    inner.WriteTo(FormatOptions.Default, buffer);
                    var bytes = buffer.ToArray();
                    var innerBody = inner.Body is null ? EmptyText() : Walk(inner.Body, depth + 1, budget);
                    return new ImapBodyPart(
                        type, subtype, parameters, id, description, Encoding(entity), bytes.Length, CountLines(bytes), BuildEnvelope(inner), innerBody, [],
                        disposition, dispositionParameters);
                }

            case MimePart part:
                var size = 0L;
                long? lines = null;
                if (part.Content?.Stream is { } content)
                {
                    content.Position = 0;
                    size = content.Length;
                    if (type == "TEXT")
                    {
                        lines = CountLines(content);
                    }
                }
                else if (type == "TEXT")
                {
                    lines = 0;
                }

                // A text part with no Content-Type header at all is US-ASCII by the RFC 2045 default.
                if (type == "TEXT" && !entity.Headers.Contains(HeaderId.ContentType) && parameters.Count == 0)
                {
                    parameters = [new ImapParameter("CHARSET", "US-ASCII")];
                }

                return new ImapBodyPart(type, subtype, parameters, id, description, Encoding(entity), size, lines, null, null, [], disposition, dispositionParameters);

            default:
                // A message/rfc822 part whose inner message did not parse, or any other entity: an opaque leaf of no size.
                return new ImapBodyPart(type, subtype, parameters, id, description, Encoding(entity), 0, null, null, null, [], disposition, dispositionParameters);
        }
    }

    private static string Encoding(MimeEntity entity)
    {
        var value = entity.Headers[HeaderId.ContentTransferEncoding]?.Trim();
        return string.IsNullOrEmpty(value) ? "7BIT" : value.ToUpperInvariant();
    }

    private static ImapBodyPart EmptyText() =>
        new("TEXT", "PLAIN", [new ImapParameter("CHARSET", "US-ASCII")], null, null, "7BIT", 0, 0, null, null, [], null, []);

    private static List<ImapParameter> Parameters(ParameterList list)
    {
        var result = new List<ImapParameter>();
        foreach (var parameter in list)
        {
            result.Add(new ImapParameter(parameter.Name, parameter.Value ?? string.Empty));
        }

        return result;
    }

    private static ImapEnvelope BuildEnvelope(MimeMessage message) => new(
        message.Headers[HeaderId.Date]?.Trim(),
        message.Headers[HeaderId.Subject]?.Trim(),
        Addresses(message.From),
        message.Sender is null ? [] : Addresses([message.Sender]),
        Addresses(message.ReplyTo),
        Addresses(message.To),
        Addresses(message.Cc),
        Addresses(message.Bcc),
        message.Headers[HeaderId.InReplyTo]?.Trim(),
        message.Headers[HeaderId.MessageId]?.Trim());

    private static List<ImapAddress> Addresses(IEnumerable<InternetAddress> list)
    {
        var result = new List<ImapAddress>();
        foreach (var address in list)
        {
            if (result.Count >= 64)
            {
                break;
            }

            switch (address)
            {
                case GroupAddress group:
                    // RFC 3501: a group starts with (NIL NIL name NIL) and ends with (NIL NIL NIL NIL).
                    result.Add(new ImapAddress(null, null, group.Name, null));
                    foreach (var member in group.Members)
                    {
                        if (member is MailboxAddress inner)
                        {
                            result.Add(Mailbox(inner));
                        }
                    }

                    result.Add(new ImapAddress(null, null, null, null));
                    break;
                case MailboxAddress mailbox:
                    result.Add(Mailbox(mailbox));
                    break;
            }
        }

        return result;
    }

    private static ImapAddress Mailbox(MailboxAddress mailbox)
    {
        var address = mailbox.Address ?? string.Empty;
        var at = address.LastIndexOf('@');
        var local = at < 0 ? address : address[..at];
        var host = at < 0 ? null : address[(at + 1)..];
        if (host is { Length: > 0 })
        {
            try
            {
                host = _idn.GetAscii(host);
            }
            catch (ArgumentException)
            {
                // Keep the text as it is; the writer makes it 7-bit.
            }
        }

        return new ImapAddress(string.IsNullOrEmpty(mailbox.Name) ? null : mailbox.Name, null, local, host);
    }

    private static long CountLines(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return CountLines(stream);
    }

    /// <summary>The lines of a stream: its LF count, plus one when the last line has no end. Reads in blocks; nothing is buffered whole.</summary>
    private static long CountLines(Stream stream)
    {
        var buffer = new byte[8192];
        long lines = 0;
        var last = (byte)'\n';
        var any = false;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            any = true;
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == (byte)'\n')
                {
                    lines++;
                }
            }

            last = buffer[read - 1];
        }

        return !any || last == (byte)'\n' ? lines : lines + 1;
    }

    private sealed class Budget(int max)
    {
        public int Max { get; } = max;

        public int Parts { get; set; }
    }
}
