using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Bazaar.Client.Vault;

/// <summary>
/// Turns Vault text into inlines (doc 18; doc 101 section 1.1): <c>[[wiki-links]]</c> read as links (accent text, underlined, the
/// brackets dropped, an alias after <c>|</c> shown instead of the target), and the words of the query are marked with the
/// <c>color.accent.subtle</c> fill. Text only: nothing in a note runs or navigates.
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
    internal static bool HasWikiLinks(string text) => WikiLink().IsMatch(text);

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

    /// <summary>Fills <paramref name="block"/> with <paramref name="text"/>: wiki-links as links, the terms marked.</summary>
    internal static void Fill(TextBlock block, string text, IReadOnlyList<string> terms)
    {
        ArgumentNullException.ThrowIfNull(block);
        var inlines = new InlineCollection();
        var at = 0;
        foreach (Match link in WikiLink().Matches(text))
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
