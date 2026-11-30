using System.Globalization;
using System.Text;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Mail.Parsing;
using MimeKit;

namespace Bazaar.Server.Mail.MimeKit.Imap;

/// <summary>
/// MimeKit implementation of <see cref="IImapMessagePartReader"/>. MimeKit gives the tree (so the part numbers match what
/// <see cref="MimeKitImapStructureReader"/> reports in BODYSTRUCTURE); the byte ranges come from the raw message itself, by cutting
/// header blocks at their blank line and a multipart body at its boundary delimiters, so every range is the stored bytes, never a
/// re-serialisation. A multipart whose delimiters do not give as many segments as MimeKit found children gets no child entries
/// (its parts answer NIL) rather than a wrong cut. It uses the inbound parser's <see cref="MailLimits"/> and returns null over a
/// limit or for a message it cannot read; nothing here throws.
/// </summary>
public sealed class MimeKitImapPartReader(MailLimits limits) : IImapMessagePartReader
{
    public MimeKitImapPartReader() : this(MailLimits.Defaults) { }

    /// <inheritdoc />
    public ImapPartMap? Read(ReadOnlyMemory<byte> raw)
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

            var bytes = raw.ToArray();
            using var stream = new MemoryStream(bytes, writable: false);
            var message = MimeMessage.Load(options, stream, MimeContentStorage.Source);
            var parts = new Dictionary<string, ImapPartRanges>(StringComparer.Ordinal);
            if (message.Body is not null)
            {
                new Walker(bytes, parts, limits.MaxDepth, limits.MaxParts).Container(message.Body, 0, bytes.Length, string.Empty, 1);
            }

            return new ImapPartMap(parts);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Malformed input, a tripped limit or a library fault: no part can be served.
            return null;
        }
    }

    private sealed class Walker(byte[] raw, Dictionary<string, ImapPartRanges> parts, int maxDepth, int maxParts)
    {
        private int _count;

        /// <summary>A body that numbers its parts: a multipart numbers its children, any other body is part 1. The span is the whole entity, headers included.</summary>
        public void Container(MimeEntity body, int start, int end, string prefix, int depth)
        {
            if (body is Multipart multipart)
            {
                Enter(depth);
                Children(multipart, start, end, prefix, depth);
            }
            else
            {
                Part(body, start, end, Join(prefix, 1), depth);
            }
        }

        private void Part(MimeEntity entity, int start, int end, string path, int depth)
        {
            Enter(depth);
            var headerLength = HeaderLength(start, end);
            var bodyStart = start + headerLength;
            ImapByteRange? header = null;
            ImapByteRange? text = null;
            MimeEntity? inner = null;
            if (entity is MessagePart { Message.Body: { } innerBody })
            {
                // An rfc822 part: its body is the encapsulated message, whose own header and body are HEADER and TEXT.
                inner = innerBody;
                var innerHeader = HeaderLength(bodyStart, end);
                header = new ImapByteRange(bodyStart, innerHeader);
                text = new ImapByteRange(bodyStart + innerHeader, end - bodyStart - innerHeader);
            }

            parts[path] = new ImapPartRanges(new ImapByteRange(start, headerLength), new ImapByteRange(bodyStart, end - bodyStart), header, text);
            if (entity is Multipart multipart)
            {
                Children(multipart, start, end, path, depth);
            }
            else if (inner is not null)
            {
                Container(inner, bodyStart, end, path, depth + 1);
            }
        }

        private void Children(Multipart multipart, int start, int end, string prefix, int depth)
        {
            var segments = Segments(multipart.Boundary, start + HeaderLength(start, end), end);
            if (segments is null || segments.Count != multipart.Count)
            {
                return;
            }

            for (var i = 0; i < segments.Count; i++)
            {
                Part(multipart[i], segments[i].Start, segments[i].End, Join(prefix, i + 1), depth + 1);
            }
        }

        private void Enter(int depth)
        {
            if (depth > maxDepth || ++_count > maxParts)
            {
                throw new InvalidDataException("MIME structure over the limits.");
            }
        }

        private static string Join(string prefix, int number)
        {
            var text = number.ToString(CultureInfo.InvariantCulture);
            return prefix.Length == 0 ? text : prefix + "." + text;
        }

        /// <summary>
        /// The segments between the delimiter lines of a multipart body: each starts after a delimiter line and ends before the line end
        /// that precedes the next delimiter (that line end belongs to the delimiter). An unterminated multipart ends at its body's end.
        /// </summary>
        private List<(int Start, int End)>? Segments(string? boundary, int start, int end)
        {
            if (string.IsNullOrEmpty(boundary) || boundary.Length > 200)
            {
                return null;
            }

            var delimiter = Encoding.Latin1.GetBytes("--" + boundary);
            var result = new List<(int Start, int End)>();
            var segmentStart = -1;
            var position = start;
            while (position < end)
            {
                var newline = Array.IndexOf(raw, (byte)'\n', position, end - position);
                var lineEnd = newline < 0 ? end : newline;
                if (IsDelimiter(position, lineEnd, delimiter, out var closing))
                {
                    if (segmentStart >= 0)
                    {
                        result.Add((segmentStart, TrimLineEnd(segmentStart, position)));
                    }

                    if (closing)
                    {
                        return result;
                    }

                    segmentStart = lineEnd + 1;
                }

                position = lineEnd + 1;
            }

            if (segmentStart >= 0 && segmentStart <= end)
            {
                result.Add((segmentStart, end));
            }

            return result;
        }

        private bool IsDelimiter(int lineStart, int lineEnd, byte[] delimiter, out bool closing)
        {
            closing = false;
            if (lineEnd - lineStart < delimiter.Length || !raw.AsSpan(lineStart, delimiter.Length).SequenceEqual(delimiter))
            {
                return false;
            }

            var at = lineStart + delimiter.Length;
            if (at + 2 <= lineEnd && raw[at] == (byte)'-' && raw[at + 1] == (byte)'-')
            {
                closing = true;
                at += 2;
            }

            // Only transport padding (spaces, tabs, a CR) may follow the delimiter on its line.
            for (; at < lineEnd; at++)
            {
                if (raw[at] is not ((byte)' ' or (byte)'\t' or (byte)'\r'))
                {
                    closing = false;
                    return false;
                }
            }

            return true;
        }

        private int TrimLineEnd(int segmentStart, int delimiterLineStart)
        {
            var end = delimiterLineStart;
            if (end > segmentStart && raw[end - 1] == (byte)'\n')
            {
                end--;
                if (end > segmentStart && raw[end - 1] == (byte)'\r')
                {
                    end--;
                }
            }

            return end;
        }

        /// <summary>The length of the header block in [start, end), blank line included; a block with no blank line is all header.</summary>
        private int HeaderLength(int start, int end)
        {
            var span = raw.AsSpan(start, end - start);
            if (span.Length > 0 && span[0] == (byte)'\n')
            {
                return 1;
            }

            if (span.Length > 1 && span[0] == (byte)'\r' && span[1] == (byte)'\n')
            {
                return 2;
            }

            for (var i = 0; i < span.Length; i++)
            {
                if (span[i] != (byte)'\n')
                {
                    continue;
                }

                if (i + 1 < span.Length && span[i + 1] == (byte)'\n')
                {
                    return i + 2;
                }

                if (i + 2 < span.Length && span[i + 1] == (byte)'\r' && span[i + 2] == (byte)'\n')
                {
                    return i + 3;
                }
            }

            return span.Length;
        }
    }
}
