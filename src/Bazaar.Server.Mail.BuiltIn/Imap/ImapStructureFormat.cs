using System.Globalization;
using System.Text;

namespace Bazaar.Server.Mail.BuiltIn.Imap;

/// <summary>
/// Writes ENVELOPE and BODYSTRUCTURE in the syntax of RFC 3501 section 7.4.2. Every string that came from a message goes through
/// <see cref="Text"/> or <see cref="Ascii"/>: control characters (CR and LF among them) become spaces, quote and backslash are escaped,
/// and a non-ASCII character leaves as an RFC 2047 encoded word, so a header value can never end the string, start a literal or add a
/// line to the response. The output is always 7-bit and a quoted string; no literal is ever written.
/// </summary>
internal static class ImapStructureFormat
{
    private const int _maxTextChars = 1024;
    private const int _maxAddresses = 64;
    private const int _maxParameters = 16;
    private const int _maxParts = 64;
    private const int _maxDepth = 8;
    private const int _encodedWordBytes = 42;

    private static readonly ImapEnvelope _emptyEnvelope = new(null, null, [], [], [], [], [], [], null, null);

    /// <summary>NIL, or a quoted string of the text (non-ASCII as RFC 2047 encoded words).</summary>
    public static string Text(string? value)
    {
        if (value is null)
        {
            return "NIL";
        }

        var clean = Sanitize(value, _maxTextChars);
        return ImapSyntax.Quote(IsAscii(clean) ? clean : EncodeWords(clean));
    }

    /// <summary>NIL, or a quoted string of a value that must stay 7-bit (a date, an id, a MIME token): any other character becomes <c>?</c>.</summary>
    public static string Ascii(string? value)
    {
        if (value is null)
        {
            return "NIL";
        }

        var clean = Sanitize(value, _maxTextChars);
        var builder = new StringBuilder(clean.Length);
        foreach (var c in clean)
        {
            builder.Append(c < 0x80 ? c : '?');
        }

        return ImapSyntax.Quote(builder.ToString());
    }

    /// <summary>The envelope: <c>(date subject from sender reply-to to cc bcc in-reply-to message-id)</c>. Sender and reply-to default to from.</summary>
    public static string Envelope(ImapEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var from = envelope.From ?? [];
        var sender = envelope.Sender is { Count: > 0 } ? envelope.Sender : from;
        var replyTo = envelope.ReplyTo is { Count: > 0 } ? envelope.ReplyTo : from;
        return "(" + Ascii(envelope.Date) + " " + Text(envelope.Subject) + " " + Addresses(from) + " " + Addresses(sender) + " "
            + Addresses(replyTo) + " " + Addresses(envelope.To) + " " + Addresses(envelope.Cc) + " " + Addresses(envelope.Bcc) + " "
            + Ascii(envelope.InReplyTo) + " " + Ascii(envelope.MessageId) + ")";
    }

    /// <summary>The address list: NIL when empty, else <c>((name adl mailbox host) ...)</c>.</summary>
    public static string Addresses(IReadOnlyList<ImapAddress>? list)
    {
        if (list is null || list.Count == 0)
        {
            return "NIL";
        }

        var builder = new StringBuilder("(");
        foreach (var address in list.Take(_maxAddresses))
        {
            builder.Append('(').Append(Text(address.Name)).Append(' ').Append(Ascii(address.Route)).Append(' ')
                .Append(Ascii(address.Mailbox)).Append(' ').Append(Ascii(address.Host)).Append(')');
        }

        return builder.Append(')').ToString();
    }

    /// <summary>
    /// The body structure. <paramref name="extended"/> true is BODYSTRUCTURE (extension data: disposition, with NIL for MD5, language
    /// and location); false is the non-extensible BODY form. A tree deeper or wider than the caps is cut: the cut part is written as an
    /// empty <c>application/octet-stream</c>.
    /// </summary>
    public static string Structure(ImapBodyPart body, bool extended)
    {
        ArgumentNullException.ThrowIfNull(body);
        var builder = new StringBuilder();
        var parts = 0;
        WritePart(builder, body, extended, 1, ref parts);
        return builder.ToString();
    }

    /// <summary>The safe minimal structure of a message that cannot be read or parsed: plain US-ASCII text of its size and line count.</summary>
    public static ImapMessageStructure Minimal(ReadOnlySpan<byte> raw)
    {
        var header = ImapMessageParts.HeaderLength(raw);
        var headerBytes = raw[..header];
        var body = raw[header..];
        var envelope = new ImapEnvelope(
            ImapMessageParts.FieldValue(headerBytes, "Date"), ImapMessageParts.FieldValue(headerBytes, "Subject"),
            [], [], [], [], [], [],
            ImapMessageParts.FieldValue(headerBytes, "In-Reply-To"), ImapMessageParts.FieldValue(headerBytes, "Message-ID"));
        return new ImapMessageStructure(envelope, MinimalPart(body));
    }

    /// <summary>A plain US-ASCII text part of the given bytes.</summary>
    public static ImapBodyPart MinimalPart(ReadOnlySpan<byte> body) =>
        new("TEXT", "PLAIN", [new ImapParameter("CHARSET", "US-ASCII")], null, null, "7BIT", body.Length, CountLines(body), null, null, [], null, []);

    /// <summary>The number of lines of a text body: its LF count, plus one when the last line has no end.</summary>
    public static long CountLines(ReadOnlySpan<byte> body)
    {
        if (body.IsEmpty)
        {
            return 0;
        }

        long lines = 0;
        foreach (var b in body)
        {
            if (b == (byte)'\n')
            {
                lines++;
            }
        }

        return body[^1] == (byte)'\n' ? lines : lines + 1;
    }

    private static void WritePart(StringBuilder builder, ImapBodyPart part, bool extended, int depth, ref int parts)
    {
        if (++parts > _maxParts || depth > _maxDepth)
        {
            var cut = new ImapBodyPart("APPLICATION", "OCTET-STREAM", [], null, null, "7BIT", 0, null, null, null, [], null, []);
            WriteLeaf(builder, cut, extended, depth, ref parts);
            return;
        }

        if (part.Children is { Count: > 0 } || Token(part.Type, "TEXT") == "MULTIPART")
        {
            builder.Append('(');
            var any = false;
            foreach (var child in part.Children ?? [])
            {
                if (parts >= _maxParts)
                {
                    // Past the part cap: the rest of the siblings are dropped, not written.
                    break;
                }

                WritePart(builder, child, extended, depth + 1, ref parts);
                any = true;
            }

            if (!any)
            {
                // A multipart with no readable child still needs one body to be valid.
                WriteLeaf(builder, MinimalPart([]), extended, depth + 1, ref parts);
            }

            builder.Append(' ').Append(Ascii(Token(part.Subtype, "MIXED")));
            if (extended)
            {
                builder.Append(' ').Append(Parameters(part.Parameters)).Append(' ').Append(Disposition(part)).Append(" NIL NIL");
            }

            builder.Append(')');
            return;
        }

        WriteLeaf(builder, part, extended, depth, ref parts);
    }

    private static void WriteLeaf(StringBuilder builder, ImapBodyPart part, bool extended, int depth, ref int parts)
    {
        var type = Token(part.Type, "TEXT");
        var subtype = Token(part.Subtype, "PLAIN");
        builder.Append('(').Append(Ascii(type)).Append(' ').Append(Ascii(subtype)).Append(' ').Append(Parameters(part.Parameters)).Append(' ')
            .Append(Ascii(part.Id)).Append(' ').Append(Text(part.Description)).Append(' ')
            .Append(Ascii(Token(part.Encoding, "7BIT"))).Append(' ').Append(Math.Max(0, part.Size).ToString(CultureInfo.InvariantCulture));
        if (type == "MESSAGE" && subtype == "RFC822")
        {
            // A message/rfc822 part always carries the envelope and body of the inner message and its line count.
            builder.Append(' ').Append(Envelope(part.Envelope ?? _emptyEnvelope)).Append(' ');
            WritePart(builder, part.Body ?? MinimalPart([]), extended, depth + 1, ref parts);
            builder.Append(' ').Append(Math.Max(0, part.Lines ?? 0).ToString(CultureInfo.InvariantCulture));
        }
        else if (type == "TEXT")
        {
            builder.Append(' ').Append(Math.Max(0, part.Lines ?? 0).ToString(CultureInfo.InvariantCulture));
        }

        if (extended)
        {
            builder.Append(" NIL ").Append(Disposition(part)).Append(" NIL NIL");
        }

        builder.Append(')');
    }

    private static string Disposition(ImapBodyPart part) =>
        part.Disposition is { Length: > 0 } disposition
            ? "(" + Ascii(Token(disposition, "ATTACHMENT")) + " " + Parameters(part.DispositionParameters) + ")"
            : "NIL";

    private static string Parameters(IReadOnlyList<ImapParameter>? parameters)
    {
        if (parameters is null || parameters.Count == 0)
        {
            return "NIL";
        }

        var builder = new StringBuilder("(");
        var first = true;
        foreach (var parameter in parameters.Take(_maxParameters))
        {
            if (!first)
            {
                builder.Append(' ');
            }

            first = false;
            builder.Append(Ascii(parameter.Name.ToUpperInvariant())).Append(' ').Append(Text(parameter.Value));
        }

        return builder.Append(')').ToString();
    }

    /// <summary>An upper-case MIME token: only letters, digits and a few symbols survive; an empty result becomes the fallback.</summary>
    private static string Token(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var builder = new StringBuilder();
        foreach (var c in value.Trim().Take(64))
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '+' or '_')
            {
                builder.Append(char.ToUpperInvariant(c));
            }
        }

        return builder.Length == 0 ? fallback : builder.ToString();
    }

    /// <summary>Control characters, line and paragraph separators become spaces; the text is cut at the cap without splitting a surrogate pair.</summary>
    private static string Sanitize(string value, int max)
    {
        var length = Math.Min(value.Length, max);
        if (length > 0 && length < value.Length && char.IsHighSurrogate(value[length - 1]))
        {
            length--;
        }

        var builder = new StringBuilder(length);
        for (var i = 0; i < length; i++)
        {
            var c = value[i];
            builder.Append(c < 0x20 || c == 0x7F || (c >= 0x80 && c < 0xA0) || c == (char)0x2028 || c == (char)0x2029 ? ' ' : c);
        }

        return builder.ToString();
    }

    private static bool IsAscii(string text)
    {
        foreach (var c in text)
        {
            if (c >= 0x80)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>RFC 2047 encoded words (UTF-8, base64), each at most 75 characters, split between characters and joined by spaces.</summary>
    private static string EncodeWords(string text)
    {
        var words = new List<string>();
        var chunk = new List<byte>();
        var scratch = new byte[8];
        for (var i = 0; i < text.Length; i++)
        {
            var length = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
            // A lone surrogate encodes as the replacement character, never as invalid UTF-8.
            var count = Encoding.UTF8.GetBytes(text.AsSpan(i, length), scratch);
            if (chunk.Count + count > _encodedWordBytes)
            {
                words.Add(Word(chunk));
                chunk.Clear();
            }

            for (var j = 0; j < count; j++)
            {
                chunk.Add(scratch[j]);
            }

            i += length - 1;
        }

        if (chunk.Count > 0)
        {
            words.Add(Word(chunk));
        }

        return string.Join(' ', words);
    }

    private static string Word(List<byte> bytes) => "=?utf-8?B?" + Convert.ToBase64String(bytes.ToArray()) + "?=";
}

/// <summary>
/// The structure reader used when no MIME provider is composed: the envelope carries only the date, subject and ids found in the
/// header, and the body is always the minimal plain-text structure. A mail client can still list and open messages (BODY[] works);
/// it just sees no addresses or attachments.
/// </summary>
internal sealed class MinimalImapStructureReader : IImapMessageStructureReader
{
    /// <summary>The shared instance.</summary>
    public static MinimalImapStructureReader Instance { get; } = new();

    /// <inheritdoc />
    public ImapMessageStructure? Read(ReadOnlyMemory<byte> raw) => ImapStructureFormat.Minimal(raw.Span);
}
