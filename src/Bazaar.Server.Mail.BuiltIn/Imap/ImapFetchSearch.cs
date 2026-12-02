using System.Globalization;
using System.Text;

namespace Bazaar.Server.Mail.BuiltIn.Imap;

/// <summary>Why a FETCH or SEARCH argument was not accepted.</summary>
internal enum ImapParseError
{
    /// <summary>Accepted.</summary>
    None,

    /// <summary>Malformed: the server answers BAD.</summary>
    Syntax,

    /// <summary>Well formed but not built (OR, keywords, ...): the server answers NO.</summary>
    Unsupported,
}

/// <summary>What a FETCH item asks for.</summary>
internal enum FetchKind
{
    Flags,
    Uid,
    Size,
    InternalDate,
    Body,
    Envelope,

    /// <summary>BODYSTRUCTURE (extended) or BODY without a section (the non-extensible form); <see cref="FetchItem.Name"/> tells which.</summary>
    Structure,
}

/// <summary>Which part of the message a body item asks for.</summary>
internal enum SectionKind
{
    Full,
    Header,
    Text,
    HeaderFields,
    HeaderFieldsNot,

    /// <summary>The MIME header block of a numbered part (BODY[n.MIME]); without a part number it is invalid and answers NIL.</summary>
    Mime,
}

/// <summary>One FETCH item. <see cref="Name"/> is the label of the answer (<c>BODY[HEADER]</c>, <c>RFC822.SIZE</c>, ...).</summary>
internal sealed record FetchItem(
    FetchKind Kind,
    string Name,
    SectionKind Section = SectionKind.Full,
    bool Peek = true,
    IReadOnlyList<string>? Fields = null,
    long? PartialStart = null,
    long? PartialLength = null,
    IReadOnlyList<int>? PartPath = null)
{
    /// <summary>True for BODY[n...] with a part number, which needs the MIME part reader.</summary>
    public bool Numbered => PartPath is not null;
}

/// <summary>
/// Parses the item list of a FETCH. Supports FLAGS, UID, RFC822.SIZE, INTERNALDATE, ENVELOPE, BODYSTRUCTURE, BODY, the macros ALL, FAST
/// and FULL, RFC822*, and BODY[] / BODY.PEEK[] with HEADER, TEXT, HEADER.FIELDS, HEADER.FIELDS.NOT, numbered parts (<c>1.2</c>) and
/// their MIME, HEADER, TEXT and HEADER.FIELDS sections. A section that is well formed but names nothing (part 0, MIME without a
/// part) parses and answers NIL; a malformed one is a syntax error.
/// </summary>
internal static class ImapFetchParser
{
    private const int _maxItems = 16;
    private const int _maxFields = 32;
    private const int _maxPathLength = 16;

    public static ImapParseError TryParse(string text, out List<FetchItem> items)
    {
        items = [];
        text = text.Trim();
        if (text.Length is 0 or > 2048)
        {
            return ImapParseError.Syntax;
        }

        if (text[0] == '(')
        {
            if (text[^1] != ')')
            {
                return ImapParseError.Syntax;
            }

            text = text[1..^1];
        }

        foreach (var raw in SplitItems(text))
        {
            if (items.Count >= _maxItems)
            {
                return ImapParseError.Syntax;
            }

            var error = ParseOne(raw, items);
            if (error != ImapParseError.None)
            {
                return error;
            }
        }

        return items.Count == 0 ? ImapParseError.Syntax : ImapParseError.None;
    }

    /// <summary>Splits on spaces outside brackets, so <c>BODY[HEADER.FIELDS (FROM TO)]</c> stays one item.</summary>
    private static List<string> SplitItems(string text)
    {
        var result = new List<string>();
        var depth = 0;
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '[')
            {
                depth++;
            }
            else if (c == ']' && depth > 0)
            {
                depth--;
            }

            if (c == ' ' && depth == 0)
            {
                if (start >= 0)
                {
                    result.Add(text[start..i]);
                    start = -1;
                }

                continue;
            }

            if (start < 0)
            {
                start = i;
            }
        }

        if (start >= 0)
        {
            result.Add(text[start..]);
        }

        return result;
    }

    private static ImapParseError ParseOne(string raw, List<FetchItem> items)
    {
        var open = raw.IndexOf('[', StringComparison.Ordinal);
        var name = (open < 0 ? raw : raw[..open]).ToUpperInvariant();
        if (open < 0)
        {
            switch (name)
            {
                case "FLAGS":
                    items.Add(new FetchItem(FetchKind.Flags, "FLAGS"));
                    return ImapParseError.None;
                case "UID":
                    items.Add(new FetchItem(FetchKind.Uid, "UID"));
                    return ImapParseError.None;
                case "RFC822.SIZE":
                    items.Add(new FetchItem(FetchKind.Size, "RFC822.SIZE"));
                    return ImapParseError.None;
                case "INTERNALDATE":
                    items.Add(new FetchItem(FetchKind.InternalDate, "INTERNALDATE"));
                    return ImapParseError.None;
                case "FAST":
                    items.Add(new FetchItem(FetchKind.Flags, "FLAGS"));
                    items.Add(new FetchItem(FetchKind.InternalDate, "INTERNALDATE"));
                    items.Add(new FetchItem(FetchKind.Size, "RFC822.SIZE"));
                    return ImapParseError.None;
                case "ENVELOPE":
                    items.Add(new FetchItem(FetchKind.Envelope, "ENVELOPE"));
                    return ImapParseError.None;
                case "BODYSTRUCTURE":
                    items.Add(new FetchItem(FetchKind.Structure, "BODYSTRUCTURE"));
                    return ImapParseError.None;
                case "BODY":
                    // Without a section this is the non-extensible body structure (RFC 3501 section 6.4.5).
                    items.Add(new FetchItem(FetchKind.Structure, "BODY"));
                    return ImapParseError.None;
                case "ALL":
                    items.Add(new FetchItem(FetchKind.Flags, "FLAGS"));
                    items.Add(new FetchItem(FetchKind.InternalDate, "INTERNALDATE"));
                    items.Add(new FetchItem(FetchKind.Size, "RFC822.SIZE"));
                    items.Add(new FetchItem(FetchKind.Envelope, "ENVELOPE"));
                    return ImapParseError.None;
                case "FULL":
                    items.Add(new FetchItem(FetchKind.Flags, "FLAGS"));
                    items.Add(new FetchItem(FetchKind.InternalDate, "INTERNALDATE"));
                    items.Add(new FetchItem(FetchKind.Size, "RFC822.SIZE"));
                    items.Add(new FetchItem(FetchKind.Envelope, "ENVELOPE"));
                    items.Add(new FetchItem(FetchKind.Structure, "BODY"));
                    return ImapParseError.None;
                case "RFC822":
                    items.Add(new FetchItem(FetchKind.Body, "RFC822", SectionKind.Full, Peek: false));
                    return ImapParseError.None;
                case "RFC822.HEADER":
                    items.Add(new FetchItem(FetchKind.Body, "RFC822.HEADER", SectionKind.Header));
                    return ImapParseError.None;
                case "RFC822.TEXT":
                    items.Add(new FetchItem(FetchKind.Body, "RFC822.TEXT", SectionKind.Text, Peek: false));
                    return ImapParseError.None;
                default:
                    // Any other well formed name is one this server does not build.
                    return IsAtomName(name) ? ImapParseError.Unsupported : ImapParseError.Syntax;
            }
        }

        if (name is not ("BODY" or "BODY.PEEK"))
        {
            return IsAtomName(name) ? ImapParseError.Unsupported : ImapParseError.Syntax;
        }

        var close = raw.IndexOf(']', StringComparison.Ordinal);
        if (close < open)
        {
            return ImapParseError.Syntax;
        }

        var section = raw[(open + 1)..close].Trim();
        var error = ParseSection(section, out var kind, out var fields, out var path, out var label);
        if (error != ImapParseError.None)
        {
            return error;
        }

        long? start = null;
        long? length = null;
        var tail = raw[(close + 1)..];
        if (tail.Length > 0 && !TryParsePartial(tail, out start, out length))
        {
            return ImapParseError.Syntax;
        }

        var response = "BODY[" + label + "]" + (start is { } s ? "<" + s.ToString(CultureInfo.InvariantCulture) + ">" : string.Empty);
        items.Add(new FetchItem(FetchKind.Body, response, kind, Peek: name == "BODY.PEEK", fields, start, length, path));
        return ImapParseError.None;
    }

    private static ImapParseError ParseSection(string section, out SectionKind kind, out IReadOnlyList<string>? fields, out IReadOnlyList<int>? path, out string label)
    {
        kind = SectionKind.Full;
        fields = null;
        path = null;
        label = string.Empty;
        if (section.Length == 0)
        {
            return ImapParseError.None;
        }

        // A leading run of part numbers (1, 2.1, ...), each followed by a dot when a keyword comes after it.
        var numbers = new List<int>();
        var at = 0;
        var dotAfter = false;
        while (at < section.Length && char.IsAsciiDigit(section[at]))
        {
            var begin = at;
            while (at < section.Length && char.IsAsciiDigit(section[at]))
            {
                at++;
            }

            if (at - begin > 9 || numbers.Count >= _maxPathLength)
            {
                return ImapParseError.Syntax;
            }

            numbers.Add(int.Parse(section.AsSpan(begin, at - begin), NumberStyles.None, CultureInfo.InvariantCulture));
            dotAfter = at < section.Length && section[at] == '.';
            if (!dotAfter)
            {
                break;
            }

            at++;
        }

        var prefix = numbers.Count == 0 ? string.Empty : string.Join('.', numbers) + ".";
        if (numbers.Count > 0)
        {
            path = numbers;
        }

        section = section[at..];
        if (section.Length == 0)
        {
            // BODY[1.2] is the body of part 1.2; BODY[1.2.] (a dot and nothing) is malformed.
            if (numbers.Count == 0 || dotAfter)
            {
                return numbers.Count == 0 ? ImapParseError.None : ImapParseError.Syntax;
            }

            label = prefix[..^1];
            return ImapParseError.None;
        }

        var upper = section.ToUpperInvariant();
        switch (upper)
        {
            case "HEADER":
                kind = SectionKind.Header;
                label = prefix + "HEADER";
                return ImapParseError.None;
            case "TEXT":
                kind = SectionKind.Text;
                label = prefix + "TEXT";
                return ImapParseError.None;
            case "MIME":
                kind = SectionKind.Mime;
                label = prefix + "MIME";
                return ImapParseError.None;
        }

        var not = upper.StartsWith("HEADER.FIELDS.NOT", StringComparison.Ordinal);
        if (!not && !upper.StartsWith("HEADER.FIELDS", StringComparison.Ordinal))
        {
            return ImapParseError.Syntax;
        }

        var rest = section[(not ? "HEADER.FIELDS.NOT".Length : "HEADER.FIELDS".Length)..].Trim();
        if (rest.Length < 3 || rest[0] != '(' || rest[^1] != ')')
        {
            return ImapParseError.Syntax;
        }

        var names = rest[1..^1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (names.Length is 0 or > _maxFields)
        {
            return ImapParseError.Syntax;
        }

        foreach (var field in names)
        {
            if (field.Length > 64 || !IsAtomName(field.ToUpperInvariant().Replace("-", "X", StringComparison.Ordinal).Replace("_", "X", StringComparison.Ordinal)))
            {
                return ImapParseError.Syntax;
            }
        }

        kind = not ? SectionKind.HeaderFieldsNot : SectionKind.HeaderFields;
        fields = names;
        label = prefix + (not ? "HEADER.FIELDS.NOT" : "HEADER.FIELDS") + " (" + string.Join(' ', names) + ")";
        return ImapParseError.None;
    }

    private static bool TryParsePartial(string tail, out long? start, out long? length)
    {
        start = null;
        length = null;
        if (tail.Length < 5 || tail[0] != '<' || tail[^1] != '>')
        {
            return false;
        }

        var parts = tail[1..^1].Split('.');
        if (parts.Length != 2 || !TryNumber(parts[0], out var s) || !TryNumber(parts[1], out var l) || l == 0)
        {
            return false;
        }

        start = s;
        length = l;
        return true;
    }

    private static bool TryNumber(string text, out long value)
    {
        value = 0;
        if (text.Length is 0 or > 10)
        {
            return false;
        }

        foreach (var c in text)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        value = long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
        return true;
    }

    private static bool IsAtomName(string name)
    {
        if (name.Length is 0 or > 64)
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '.'))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>What a SEARCH key tests.</summary>
internal enum SearchKind
{
    All,
    Seen,
    Unseen,
    Answered,
    Unanswered,
    Flagged,
    Unflagged,
    Deleted,
    Undeleted,
    Draft,
    Undraft,
    From,
    Subject,
    Since,
    Before,
    Uid,
    SequenceSet,
    Larger,
    Smaller,
}

/// <summary>One SEARCH key. A search is the AND of its keys.</summary>
internal sealed record SearchKey(SearchKind Kind, string? Text = null, DateOnly Date = default, long Number = 0, ImapSequenceSet? Set = null);

/// <summary>Parses the basic SEARCH keys: ALL, SEEN, UNSEEN, FROM, SUBJECT, SINCE, BEFORE, UID, LARGER, SMALLER and the flag keys. No OR or NOT.</summary>
internal static class ImapSearchParser
{
    private const int _maxKeys = 32;
    private const int _maxDepth = 4;

    public static ImapParseError TryParse(string text, out List<SearchKey> keys)
    {
        keys = [];
        var tokens = new ImapTokenizer(text);
        if (tokens.AtEnd)
        {
            return ImapParseError.Syntax;
        }

        var depth = 0;
        var first = true;
        while (!tokens.AtEnd)
        {
            if (tokens.TryConsume('('))
            {
                if (++depth > _maxDepth)
                {
                    return ImapParseError.Syntax;
                }

                continue;
            }

            if (tokens.TryConsume(')'))
            {
                if (--depth < 0)
                {
                    return ImapParseError.Syntax;
                }

                continue;
            }

            if (keys.Count >= _maxKeys || !tokens.TryReadWord(out var word))
            {
                return ImapParseError.Syntax;
            }

            var upper = word.ToUpperInvariant();
            if (first && upper == "CHARSET")
            {
                first = false;
                if (!tokens.TryReadString(out var charset) || !(charset.Equals("UTF-8", StringComparison.OrdinalIgnoreCase) || charset.Equals("US-ASCII", StringComparison.OrdinalIgnoreCase)))
                {
                    return ImapParseError.Unsupported;
                }

                continue;
            }

            first = false;
            var error = ParseKey(upper, word, tokens, keys);
            if (error != ImapParseError.None)
            {
                return error;
            }
        }

        return depth == 0 && keys.Count > 0 ? ImapParseError.None : ImapParseError.Syntax;
    }

    private static ImapParseError ParseKey(string upper, string word, ImapTokenizer tokens, List<SearchKey> keys)
    {
        switch (upper)
        {
            case "ALL": keys.Add(new SearchKey(SearchKind.All)); return ImapParseError.None;
            case "SEEN": keys.Add(new SearchKey(SearchKind.Seen)); return ImapParseError.None;
            case "UNSEEN": keys.Add(new SearchKey(SearchKind.Unseen)); return ImapParseError.None;
            case "ANSWERED": keys.Add(new SearchKey(SearchKind.Answered)); return ImapParseError.None;
            case "UNANSWERED": keys.Add(new SearchKey(SearchKind.Unanswered)); return ImapParseError.None;
            case "FLAGGED": keys.Add(new SearchKey(SearchKind.Flagged)); return ImapParseError.None;
            case "UNFLAGGED": keys.Add(new SearchKey(SearchKind.Unflagged)); return ImapParseError.None;
            case "DELETED": keys.Add(new SearchKey(SearchKind.Deleted)); return ImapParseError.None;
            case "UNDELETED": keys.Add(new SearchKey(SearchKind.Undeleted)); return ImapParseError.None;
            case "DRAFT": keys.Add(new SearchKey(SearchKind.Draft)); return ImapParseError.None;
            case "UNDRAFT": keys.Add(new SearchKey(SearchKind.Undraft)); return ImapParseError.None;
            case "FROM":
            case "SUBJECT":
                if (!tokens.TryReadString(out var text, maxLength: 256))
                {
                    return ImapParseError.Syntax;
                }

                keys.Add(new SearchKey(upper == "FROM" ? SearchKind.From : SearchKind.Subject, Text: text));
                return ImapParseError.None;
            case "SINCE":
            case "BEFORE":
                if (!tokens.TryReadString(out var dateText) || !ImapSyntax.TryParseDate(dateText, out var date))
                {
                    return ImapParseError.Syntax;
                }

                keys.Add(new SearchKey(upper == "SINCE" ? SearchKind.Since : SearchKind.Before, Date: date));
                return ImapParseError.None;
            case "LARGER":
            case "SMALLER":
                if (!tokens.TryReadWord(out var sizeText, 12) || !long.TryParse(sizeText, NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                {
                    return ImapParseError.Syntax;
                }

                keys.Add(new SearchKey(upper == "LARGER" ? SearchKind.Larger : SearchKind.Smaller, Number: size));
                return ImapParseError.None;
            case "UID":
                if (!tokens.TryReadWord(out var uidText) || !ImapSequenceSet.TryParse(uidText, out var uidSet))
                {
                    return ImapParseError.Syntax;
                }

                keys.Add(new SearchKey(SearchKind.Uid, Set: uidSet));
                return ImapParseError.None;
        }

        if (char.IsDigit(word[0]) || word[0] == '*')
        {
            if (!ImapSequenceSet.TryParse(word, out var set))
            {
                return ImapParseError.Syntax;
            }

            keys.Add(new SearchKey(SearchKind.SequenceSet, Set: set));
            return ImapParseError.None;
        }

        // OR, NOT, HEADER, BODY, TEXT, KEYWORD, ...: well formed names, not built.
        return IsKeyName(word) ? ImapParseError.Unsupported : ImapParseError.Syntax;
    }

    private static bool IsKeyName(string word)
    {
        foreach (var c in word)
        {
            if (!char.IsAsciiLetter(c))
            {
                return false;
            }
        }

        return word.Length > 0;
    }
}

/// <summary>Splits a raw message into header and body and picks header fields. Works on bytes; the message is never decoded as a whole.</summary>
internal static class ImapMessageParts
{
    /// <summary>The index where the body starts (after the blank line), and the length of the header including that blank line.</summary>
    public static int HeaderLength(ReadOnlySpan<byte> message)
    {
        for (var i = 0; i < message.Length; i++)
        {
            if (message[i] != (byte)'\n')
            {
                continue;
            }

            // A blank line right at the start, or "\n\n" / "\n\r\n".
            if (i + 1 < message.Length && message[i + 1] == (byte)'\n')
            {
                return i + 2;
            }

            if (i + 2 < message.Length && message[i + 1] == (byte)'\r' && message[i + 2] == (byte)'\n')
            {
                return i + 3;
            }
        }

        // No blank line: the whole message is header.
        return message.Length;
    }

    /// <summary>The header lines whose field name is (or, with <paramref name="exclude"/>, is not) in the list, folded lines kept whole, plus the blank line.</summary>
    public static byte[] SelectFields(ReadOnlySpan<byte> header, IReadOnlyList<string> fields, bool exclude)
    {
        var text = Encoding.Latin1.GetString(header);
        var wanted = new HashSet<string>(fields.Select(f => f.ToUpperInvariant()), StringComparer.Ordinal);
        var result = new StringBuilder();
        var lines = text.Split('\n');
        var keep = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                break;
            }

            if (line[0] is ' ' or '\t')
            {
                if (keep)
                {
                    result.Append(line).Append("\r\n");
                }

                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            var field = (colon < 0 ? line : line[..colon]).Trim().ToUpperInvariant();
            keep = wanted.Contains(field) != exclude;
            if (keep)
            {
                result.Append(line).Append("\r\n");
            }
        }

        result.Append("\r\n");
        return Encoding.Latin1.GetBytes(result.ToString());
    }

    /// <summary>The unfolded value of the first header field with this name (compared without case), or null.</summary>
    public static string? FieldValue(ReadOnlySpan<byte> header, string name)
    {
        var text = Encoding.UTF8.GetString(header);
        var lines = text.Split('\n');
        var prefix = name + ":";
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Length == 0)
            {
                return null;
            }

            if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = new StringBuilder(line[prefix.Length..].Trim());
            for (var j = i + 1; j < lines.Length; j++)
            {
                var next = lines[j].TrimEnd('\r');
                if (next.Length == 0 || (next[0] != ' ' && next[0] != '\t'))
                {
                    break;
                }

                value.Append(' ').Append(next.Trim());
            }

            return value.ToString();
        }

        return null;
    }
}
