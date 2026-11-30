using System.Globalization;
using System.Text;

namespace Bazaar.Server.Mail.BuiltIn.Imap;

/// <summary>The low-level IMAP syntax rules: tags, the command head, literal markers and quoting. Every method is total (never throws).</summary>
internal static class ImapSyntax
{
    /// <summary>Longest tag the server echoes.</summary>
    public const int MaxTagLength = 64;

    /// <summary>Most literals one command may carry (LOGIN has two, SEARCH a handful).</summary>
    public const int MaxLiteralsPerCommand = 4;

    /// <summary>Most characters one command may hold after its literals were folded in.</summary>
    public const int MaxCommandChars = 16384;

    /// <summary>True for a tag the server may echo: 1 to 64 printable ASCII characters that are not atom specials or <c>+</c>.</summary>
    public static bool IsValidTag(string tag)
    {
        if (tag.Length is 0 or > MaxTagLength)
        {
            return false;
        }

        foreach (var c in tag)
        {
            if (c <= ' ' || c >= 0x7f || c is '(' or ')' or '{' or '%' or '*' or '"' or '\\' or ']' or '+')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>True when the line holds a control character other than a tab (NUL, CR inside the line, and so on).</summary>
    public static bool HasControlCharacters(string line)
    {
        foreach (var c in line)
        {
            if ((c < ' ' && c != '\t') || c == 0x7f)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Splits <c>tag SP command [SP arguments]</c>. The command is upper-cased; the arguments keep their text.</summary>
    public static bool TrySplitHead(string line, out string tag, out string command, out string rest)
    {
        tag = command = rest = string.Empty;
        var first = line.IndexOf(' ', StringComparison.Ordinal);
        if (first <= 0)
        {
            return false;
        }

        tag = line[..first];
        var span = line.AsSpan(first).TrimStart(' ');
        if (span.IsEmpty)
        {
            return false;
        }

        var second = span.IndexOf(' ');
        if (second < 0)
        {
            command = span.ToString().ToUpperInvariant();
            return true;
        }

        command = span[..second].ToString().ToUpperInvariant();
        rest = span[(second + 1)..].TrimStart(' ').ToString();
        return true;
    }

    /// <summary>
    /// Finds a literal marker <c>{n}</c> or <c>{n+}</c> at the end of a line. <paramref name="length"/> is capped at a value no
    /// literal cap can reach, so an absurd number never overflows; the caller compares it with its cap.
    /// </summary>
    public static bool TryFindLiteral(string line, out string head, out long length, out bool nonSynchronising)
    {
        head = line;
        length = 0;
        nonSynchronising = false;
        if (line.Length < 3 || line[^1] != '}')
        {
            return false;
        }

        var open = line.LastIndexOf('{');
        if (open < 0)
        {
            return false;
        }

        var inner = line.AsSpan(open + 1, line.Length - open - 2);
        if (inner.Length > 0 && inner[^1] == '+')
        {
            nonSynchronising = true;
            inner = inner[..^1];
        }

        if (inner.Length is 0 or > 12)
        {
            nonSynchronising = false;
            return false;
        }

        foreach (var c in inner)
        {
            if (c is < '0' or > '9')
            {
                nonSynchronising = false;
                return false;
            }
        }

        length = long.Parse(inner, NumberStyles.None, CultureInfo.InvariantCulture);
        head = line[..open];
        return true;
    }

    /// <summary>
    /// Turns literal bytes into a quoted string, so the rest of the parser sees one syntax. Null when the bytes hold a control
    /// character (a LOGIN name or a SEARCH string never does) or are not valid UTF-8.
    /// </summary>
    public static string? QuoteLiteral(byte[] bytes)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (ArgumentException)
        {
            return null;
        }

        return HasControlCharacters(text) ? null : Quote(text);
    }

    /// <summary>A quoted string with <c>\</c> and <c>"</c> escaped. The text must hold no CR or LF.</summary>
    public static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    /// <summary>The INTERNALDATE form: <c>"01-Jan-2026 12:00:00 +0000"</c>.</summary>
    public static string FormatInternalDate(DateTimeOffset value) =>
        "\"" + value.ToUniversalTime().ToString("dd-MMM-yyyy HH:mm:ss", CultureInfo.InvariantCulture) + " +0000\"";

    /// <summary>Parses a SEARCH date such as <c>1-Jan-2026</c> or <c>01-jan-2026</c>.</summary>
    public static bool TryParseDate(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text, ["d-MMM-yyyy", "dd-MMM-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    /// <summary>The flags as they go on the wire: <c>(\Seen \Flagged)</c>.</summary>
    public static string FormatFlags(MailMarks flags)
    {
        var builder = new StringBuilder("(");
        void Add(MailMarks flag, string name)
        {
            if ((flags & flag) != 0)
            {
                if (builder.Length > 1)
                {
                    builder.Append(' ');
                }

                builder.Append(name);
            }
        }

        Add(MailMarks.Seen, "\\Seen");
        Add(MailMarks.Answered, "\\Answered");
        Add(MailMarks.Flagged, "\\Flagged");
        Add(MailMarks.Deleted, "\\Deleted");
        Add(MailMarks.Draft, "\\Draft");
        return builder.Append(')').ToString();
    }
}

/// <summary>Reads atoms, quoted strings and parenthesised lists from the arguments of one command. Nothing here throws on bad input.</summary>
internal sealed class ImapTokenizer(string text)
{
    private int _pos;

    /// <summary>True when only spaces are left.</summary>
    public bool AtEnd
    {
        get
        {
            SkipSpaces();
            return _pos >= text.Length;
        }
    }

    /// <summary>The next character without consuming it, or NUL at the end.</summary>
    public char Peek()
    {
        SkipSpaces();
        return _pos < text.Length ? text[_pos] : '\0';
    }

    /// <summary>Consumes <paramref name="c"/> when it is next.</summary>
    public bool TryConsume(char c)
    {
        if (Peek() != c)
        {
            return false;
        }

        _pos++;
        return true;
    }

    /// <summary>The unread text, trimmed. Consumes it.</summary>
    public string ReadRest()
    {
        SkipSpaces();
        var rest = text[_pos..].TrimEnd();
        _pos = text.Length;
        return rest;
    }

    /// <summary>
    /// Reads a quoted string or an atom. With <paramref name="wildcards"/> the list wildcards <c>*</c> and <c>%</c> are atom
    /// characters (LIST patterns). The result is at most <paramref name="maxLength"/> characters.
    /// </summary>
    public bool TryReadString(out string value, bool wildcards = false, int maxLength = 1024)
    {
        value = string.Empty;
        SkipSpaces();
        if (_pos >= text.Length)
        {
            return false;
        }

        if (text[_pos] == '"')
        {
            return TryReadQuoted(out value, maxLength);
        }

        var start = _pos;
        while (_pos < text.Length && IsAtomChar(text[_pos], wildcards))
        {
            _pos++;
        }

        if (_pos == start || _pos - start > maxLength)
        {
            return false;
        }

        value = text[start.._pos];
        return true;
    }

    /// <summary>Reads a run of non-space, non-parenthesis characters (flags such as <c>\Seen</c>, numbers, sets, dates).</summary>
    public bool TryReadWord(out string value, int maxLength = 256)
    {
        value = string.Empty;
        SkipSpaces();
        var start = _pos;
        while (_pos < text.Length && text[_pos] is not (' ' or '(' or ')' or '"'))
        {
            _pos++;
        }

        if (_pos == start || _pos - start > maxLength)
        {
            return false;
        }

        value = text[start.._pos];
        return true;
    }

    private bool TryReadQuoted(out string value, int maxLength)
    {
        value = string.Empty;
        var builder = new StringBuilder();
        _pos++;
        while (_pos < text.Length)
        {
            var c = text[_pos++];
            if (c == '"')
            {
                value = builder.ToString();
                return true;
            }

            if (c == '\\')
            {
                if (_pos >= text.Length || text[_pos] is not ('\\' or '"'))
                {
                    return false;
                }

                c = text[_pos++];
            }

            if (builder.Length >= maxLength)
            {
                return false;
            }

            builder.Append(c);
        }

        return false;
    }

    private static bool IsAtomChar(char c, bool wildcards)
    {
        if (c <= ' ' || c >= 0x7f || c is '(' or ')' or '{' or '"' or '\\' or ']')
        {
            return false;
        }

        return wildcards || c is not ('%' or '*');
    }

    private void SkipSpaces()
    {
        while (_pos < text.Length && text[_pos] == ' ')
        {
            _pos++;
        }
    }
}

/// <summary>A message set: <c>1</c>, <c>2:4</c>, <c>5:*</c>, joined by commas. <c>*</c> is the largest number in use.</summary>
internal sealed class ImapSequenceSet
{
    private const int _maxRanges = 64;
    private const long _star = long.MaxValue;

    private readonly (long Lo, long Hi)[] _ranges;

    private ImapSequenceSet((long Lo, long Hi)[] ranges) => _ranges = ranges;

    /// <summary>Parses a set. False for anything that is not one (empty parts, zero, letters, more than 64 ranges).</summary>
    public static bool TryParse(string text, out ImapSequenceSet set)
    {
        set = new ImapSequenceSet([]);
        if (text.Length is 0 or > 1024)
        {
            return false;
        }

        var ranges = new List<(long, long)>();
        foreach (var part in text.Split(','))
        {
            if (ranges.Count >= _maxRanges)
            {
                return false;
            }

            var colon = part.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                if (!TryNumber(part, out var single))
                {
                    return false;
                }

                ranges.Add((single, single));
            }
            else
            {
                if (!TryNumber(part[..colon], out var lo) || !TryNumber(part[(colon + 1)..], out var hi))
                {
                    return false;
                }

                ranges.Add((lo, hi));
            }
        }

        set = new ImapSequenceSet([.. ranges]);
        return true;
    }

    /// <summary>True when <paramref name="value"/> is in the set, with <c>*</c> meaning <paramref name="star"/> (0 when nothing exists).</summary>
    public bool Contains(long value, long star)
    {
        foreach (var (a, b) in _ranges)
        {
            var lo = a == _star ? star : a;
            var hi = b == _star ? star : b;
            if (lo > hi)
            {
                (lo, hi) = (hi, lo);
            }

            if (value >= lo && value <= hi)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryNumber(string text, out long value)
    {
        value = 0;
        if (text == "*")
        {
            value = _star;
            return true;
        }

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
        return value is >= 1 and <= uint.MaxValue;
    }
}
