using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Bazaar.Client.Vault;

/// <summary>
/// Turns Vault text into inlines (doc 18; doc 101 section 1.1): <c>[[wiki-links]]</c> read as links (accent text, underlined, the
/// brackets dropped, an alias after <c>|</c> shown instead of the target), and the words of the query are marked with the
/// <c>color.accent.subtle</c> fill. A <c>[[x]]</c> inside an inline code span or a fenced code block is not a link (doc 18 section 3,
/// the parser rule) and stays as written. Text only: nothing in a note runs or navigates.
/// </summary>
internal static partial class VaultText
{
    /// <summary>The style class on a run that marks a query match.</summary>
    internal const string MatchClass = "match";

    /// <summary>The style class on a run that shows a wiki-link.</summary>
    internal const string LinkClass = "wiki-link";

    // A query word shorter than this marks too much of a snippet to help.
    private const int _minTermLength = 2;

    /// <summary>The words of <paramref name="query"/> worth marking: split on white space, edge punctuation trimmed, two letters or more.</summary>
    internal static IReadOnlyList<string> Terms(string? query) =>
        [.. (query ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim('"', '\'', ',', '.', ';', ':', '!', '?', '(', ')', '[', ']'))
            .Where(t => t.Length >= _minTermLength)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>True when <paramref name="text"/> holds a wiki-link.</summary>
    internal static bool HasWikiLinks(string text) => Links(text).Count > 0;

    /// <summary>
    /// The wiki-links of <paramref name="text"/> that are links: every <c>[[...]]</c> except those that touch an inline code span or a
    /// fenced code block (doc 18: "<c>[[x]]</c> in code spans and fences is not a link"; code binds before links, as in CommonMark).
    /// <paramref name="fragment"/> marks text cut out of a note, such as a search snippet: it may start inside a fence, so only the code
    /// spans on each line count there and fence lines are left as written.
    /// </summary>
    internal static IReadOnlyList<Match> Links(string text, bool fragment = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        var code = fragment ? LineSpans(text) : CodeRanges(text);
        return [.. WikiLink().Matches(text).Where(link => !code.Any(range => link.Index < range.End && link.Index + link.Length > range.Start))];
    }

    /// <summary>The inline code spans of each line of <paramref name="text"/> that is not a fence line, for a fragment of a note.</summary>
    internal static IReadOnlyList<(int Start, int End)> LineSpans(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var ranges = new List<(int Start, int End)>();
        for (var at = 0; at < text.Length;)
        {
            var end = text.IndexOf('\n', at);
            var stop = end < 0 ? text.Length : end;
            if (!IsFence(text[at..stop].TrimEnd('\r'), out _, out _, out _))
            {
                Spans(text, at, stop, ranges);
            }

            at = stop + 1;
        }

        return ranges;
    }

    /// <summary>
    /// The ranges of <paramref name="text"/> that are code, in order: fenced code blocks (a line of three or more backticks or tildes,
    /// indented at most three spaces, up to a closing fence of the same character at least as long, or the end of the text) and, outside
    /// them, inline code spans (a run of backticks up to the next run of the same length; an unmatched run is literal text). Follows
    /// CommonMark for these two forms, the ones doc 18 names.
    /// </summary>
    internal static IReadOnlyList<(int Start, int End)> CodeRanges(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var ranges = new List<(int Start, int End)>();
        var proseStart = 0;
        var at = 0;
        (char Mark, int Length, int Start)? fence = null;
        while (at < text.Length)
        {
            var end = text.IndexOf('\n', at);
            var next = end < 0 ? text.Length : end + 1;
            var line = text[at..(end < 0 ? text.Length : end)].TrimEnd('\r');
            if (fence is { } open)
            {
                if (IsFence(line, out var mark, out var length, out var info) && mark == open.Mark && length >= open.Length && info.Length == 0)
                {
                    ranges.Add((open.Start, next));
                    fence = null;
                    proseStart = next;
                }
            }
            else if (IsFence(line, out var mark, out var length, out var info) && !(mark == '`' && info.Contains('`', StringComparison.Ordinal)))
            {
                Spans(text, proseStart, at, ranges);
                fence = (mark, length, at);
            }

            at = next;
        }

        if (fence is { } unclosed)
        {
            ranges.Add((unclosed.Start, text.Length));
        }
        else
        {
            Spans(text, proseStart, text.Length, ranges);
        }

        ranges.Sort();
        return ranges;
    }

    // A fence line: up to three spaces, then three or more of one backtick or tilde, then the info string.
    private static bool IsFence(string line, out char mark, out int length, out string info)
    {
        mark = '\0';
        length = 0;
        info = string.Empty;
        var indent = 0;
        while (indent < line.Length && indent < 4 && line[indent] == ' ') indent++;
        if (indent > 3 || indent >= line.Length || line[indent] is not ('`' or '~')) return false;
        mark = line[indent];
        var run = indent;
        while (run < line.Length && line[run] == mark) run++;
        length = run - indent;
        info = line[run..].Trim();
        return length >= 3;
    }

    // Inline code spans between from and to: a backtick run opens a span that the next run of the same length closes. A run after an
    // odd number of backslashes is escaped and opens nothing.
    private static void Spans(string text, int from, int to, List<(int Start, int End)> ranges)
    {
        var at = from;
        while (at < to)
        {
            var open = text.IndexOf('`', at, to - at);
            if (open < 0) return;
            var length = Run(text, open, to);
            if (Escaped(text, open, from))
            {
                at = open + length;
                continue;
            }

            var close = -1;
            for (var look = open + length; look < to;)
            {
                var candidate = text.IndexOf('`', look, to - look);
                if (candidate < 0) break;
                var run = Run(text, candidate, to);
                if (run == length)
                {
                    close = candidate;
                    break;
                }

                look = candidate + run;
            }

            if (close < 0)
            {
                at = open + length;
                continue;
            }

            ranges.Add((open, close + length));
            at = close + length;
        }
    }

    private static int Run(string text, int start, int to)
    {
        var end = start;
        while (end < to && text[end] == '`') end++;
        return end - start;
    }

    private static bool Escaped(string text, int index, int from)
    {
        var slashes = 0;
        for (var i = index - 1; i >= from && text[i] == '\\'; i--) slashes++;
        return slashes % 2 == 1;
    }

    /// <summary>The ranges of <paramref name="text"/> that match a term, case-insensitive, in order, overlaps merged.</summary>
    internal static IReadOnlyList<(int Start, int Length)> Matches(string text, IReadOnlyList<string> terms)
    {
        var hits = new List<(int Start, int End)>();
        foreach (var term in terms)
        {
            for (var at = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(term, at + term.Length, StringComparison.OrdinalIgnoreCase))
            {
                hits.Add((at, at + term.Length));
            }
        }

        hits.Sort();
        var merged = new List<(int Start, int Length)>();
        int start = -1, end = -1;
        foreach (var (s, e) in hits)
        {
            if (s <= end)
            {
                end = Math.Max(end, e);
                continue;
            }

            if (start >= 0) merged.Add((start, end - start));
            (start, end) = (s, e);
        }

        if (start >= 0) merged.Add((start, end - start));
        return merged;
    }

    /// <summary>
    /// Fills <paramref name="block"/> with <paramref name="text"/>: wiki-links outside code as links, the terms marked. A search snippet
    /// passes <paramref name="fragment"/> (see <see cref="Links"/>).
    /// </summary>
    internal static void Fill(TextBlock block, string text, IReadOnlyList<string> terms, bool fragment = false)
    {
        ArgumentNullException.ThrowIfNull(block);
        var inlines = new InlineCollection();
        var at = 0;
        foreach (var link in Links(text, fragment))
        {
            Marked(inlines, text[at..link.Index], terms);
            var target = link.Groups[1].Value;
            var bar = target.IndexOf('|', StringComparison.Ordinal);
            var run = new Run(bar >= 0 ? target[(bar + 1)..].Trim() : target.Trim()) { TextDecorations = TextDecorations.Underline };
            run.Classes.Add(LinkClass);
            Tint(run, TextElement.ForegroundProperty, "color.text.accent");
            inlines.Add(run);
            at = link.Index + link.Length;
        }

        Marked(inlines, text[at..], terms);
        block.Text = null;
        block.Inlines = inlines;
    }

    private static void Marked(InlineCollection inlines, string text, IReadOnlyList<string> terms)
    {
        var at = 0;
        foreach (var (start, length) in Matches(text, terms))
        {
            if (start > at) inlines.Add(new Run(text[at..start]));
            var match = new Run(text.Substring(start, length));
            match.Classes.Add(MatchClass);
            Tint(match, TextElement.BackgroundProperty, "color.accent.subtle");
            Tint(match, TextElement.ForegroundProperty, "color.text.primary");
            inlines.Add(match);
            at = start + length;
        }

        if (at < text.Length) inlines.Add(new Run(text[at..]));
    }

    // A run follows the theme once its text block is in a window (the pattern of ThemeVisuals.MemberRun).
    private static void Tint(Run run, Avalonia.AvaloniaProperty<IBrush?> property, string token) =>
        run.Bind(property, run.GetResourceObservable("Bazaar.brush." + token));

    [GeneratedRegex(@"\[\[([^\[\]\r\n]+?)\]\]")]
    private static partial Regex WikiLink();
}
