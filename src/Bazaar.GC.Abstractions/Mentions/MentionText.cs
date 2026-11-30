namespace Bazaar.Server.Gc.Mentions;

/// <summary>
/// Text rules shared by every writer that scans a message for mentions (pure, no I/O): where a mention may start and end, the
/// Markdown code mask (a mention inside a code span or fenced block is plain text), and the broadcast handles <c>@here</c> and
/// <c>@all</c> (docs/design/01 "Mentions").
/// </summary>
public static class MentionText
{
    private const string _openingPunctuation = "([{<\"'“‘«";
    private static readonly string[] _broadcastHandles = ["here", "all"];

    /// <summary>The broadcast handles found in <paramref name="text"/>, "here" or "all" without the "@", in text order.</summary>
    public static IReadOnlyList<string> FindBroadcasts(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var inCode = CodeMask(text);
        var found = new List<string>();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '@' || inCode[i] || (i > 0 && !StartsMention(text[i - 1])))
                continue;
            if (BroadcastAt(text, i + 1) is { } name)
            {
                found.Add(name);
                i += name.Length;
            }
        }

        return found;
    }

    public static bool StartsMention(char previous) =>
        char.IsWhiteSpace(previous) || _openingPunctuation.Contains(previous);

    public static bool EndsHandle(string text, int end) =>
        end == text.Length || char.IsWhiteSpace(text[end]) || char.IsPunctuation(text[end]);

    public static string? BroadcastAt(string text, int handleStart)
    {
        foreach (var name in _broadcastHandles)
        {
            if (Matches(text, handleStart, name) && EndsHandle(text, handleStart + name.Length))
                return name;
        }

        return null;
    }

    public static bool Matches(string text, int start, string handle) =>
        start + handle.Length <= text.Length
        && string.Compare(text, start, handle, 0, handle.Length, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>Marks every UTF-16 unit that sits inside a fenced code block or a code span.</summary>
    public static bool[] CodeMask(string text)
    {
        var mask = new bool[text.Length];
        MarkFencedBlocks(text, mask);
        MarkCodeSpans(text, mask);
        return mask;
    }

    private static void MarkFencedBlocks(string text, bool[] mask)
    {
        var pos = 0;
        while (pos < text.Length)
        {
            var lineEnd = LineEnd(text, pos);
            var (fenceChar, runLength) = FenceAt(text, pos, lineEnd);
            if (runLength < 3)
            {
                pos = lineEnd + 1;
                continue;
            }

            // Opening fence found. The block runs to a closing line of the same character at least as long, or to the end.
            var blockEnd = text.Length;
            var scan = lineEnd + 1;
            while (scan < text.Length)
            {
                var end = LineEnd(text, scan);
                var (closeChar, closeRun) = FenceAt(text, scan, end);
                if (closeChar == fenceChar && closeRun >= runLength && IsOnlyFence(text, scan, end, closeChar))
                {
                    blockEnd = end;
                    break;
                }

                scan = end + 1;
            }

            Array.Fill(mask, true, pos, blockEnd - pos);
            pos = blockEnd + 1;
        }
    }

    private static int LineEnd(string text, int from)
    {
        var end = text.IndexOf('\n', from);
        return end < 0 ? text.Length : end;
    }

    /// <summary>The fence character and run length of the line text[from..lineEnd), after up to any leading spaces or tabs.</summary>
    private static (char Char, int Run) FenceAt(string text, int from, int lineEnd)
    {
        var i = from;
        while (i < lineEnd && text[i] is ' ' or '\t')
            i++;
        if (i >= lineEnd || text[i] is not ('`' or '~'))
            return ('\0', 0);

        var c = text[i];
        var run = 0;
        while (i + run < lineEnd && text[i + run] == c)
            run++;
        return (c, run);
    }

    /// <summary>True when the line holds nothing but the fence after its leading spaces and tabs.</summary>
    private static bool IsOnlyFence(string text, int from, int lineEnd, char fenceChar)
    {
        var i = from;
        while (i < lineEnd && text[i] is ' ' or '\t')
            i++;
        while (i < lineEnd && text[i] == fenceChar)
            i++;
        while (i < lineEnd && text[i] is ' ' or '\t')
            i++;
        return i == lineEnd;
    }

    private static void MarkCodeSpans(string text, bool[] mask)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (mask[i] || text[i] != '`')
            {
                i++;
                continue;
            }

            var openLength = RunLengthAt(text, i);
            var close = FindClosingRun(text, mask, i + openLength, openLength);
            if (close < 0)
            {
                // No closing run: the backticks are literal text.
                i += openLength;
                continue;
            }

            Array.Fill(mask, true, i, close + openLength - i);
            i = close + openLength;
        }
    }

    private static int RunLengthAt(string text, int start)
    {
        var n = 0;
        while (start + n < text.Length && text[start + n] == '`')
            n++;
        return n;
    }

    /// <summary>The start of the next run of exactly <paramref name="length"/> unmasked backticks, or -1.</summary>
    private static int FindClosingRun(string text, bool[] mask, int from, int length)
    {
        var i = from;
        while (i < text.Length)
        {
            if (mask[i])
                return -1;
            if (text[i] != '`')
            {
                i++;
                continue;
            }

            var run = RunLengthAt(text, i);
            if (run == length)
                return i;
            i += run;
        }

        return -1;
    }
}
