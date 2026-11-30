using System.Text;

namespace Bazaar.Server.CodingEdit;

/// <summary>The result of <see cref="TextReplacer.Replace"/>: the new text, or a refusal with a reason the model can act on.</summary>
internal sealed record ReplaceOutcome(string? NewText, EditRejectReason? Reason, string? Detail)
{
    public static ReplaceOutcome Done(string text) => new(text, null, null);

    public static ReplaceOutcome Refused(EditRejectReason reason, string? detail) => new(null, reason, detail);
}

/// <summary>
/// The matcher ladder shared by search/replace edits and patch hunks: exact first, then line-ending-normalised and line-trimmed
/// matches that apply only when unique, with the replacement re-indented to the file.
/// </summary>
internal static class TextReplacer
{
    private const int _maxHintLines = 10;
    private const int _maxHintText = 160;

    /// <param name="wholeLines">Match whole lines only (patch hunks): skips the substring stage so a removed line never matches inside a longer one.</param>
    public static ReplaceOutcome Replace(string text, string search, string replace, bool replaceAll, bool wholeLines = false)
    {
        // 1. Exact.
        var exact = wholeLines ? [] : IndexesOf(text, search);
        if (exact.Count > 0)
        {
            if (exact.Count > 1 && !replaceAll)
            {
                return ReplaceOutcome.Refused(EditRejectReason.AmbiguousMatch, AmbiguityDetail(text, exact));
            }

            var targets = replaceAll ? exact : [exact[0]];
            var builder = new StringBuilder(text.Length);
            var cursor = 0;
            foreach (var index in targets)
            {
                builder.Append(text, cursor, index - cursor).Append(replace);
                cursor = index + search.Length;
            }

            builder.Append(text, cursor, text.Length - cursor);
            return ReplaceOutcome.Done(builder.ToString());
        }

        // 2. Line-based fallback (line endings, trailing whitespace, indentation).
        var crlf = text.Contains("\r\n", StringComparison.Ordinal);
        if (crlf && text.Replace("\r\n", "", StringComparison.Ordinal).Contains('\n'))
        {
            // Mixed line endings: rewriting them would touch lines the edit does not, so only an exact match is allowed.
            return ReplaceOutcome.Refused(EditRejectReason.NoMatch, NoMatchDetail(text, search));
        }

        var lf = crlf ? text.Replace("\r\n", "\n", StringComparison.Ordinal) : text;
        var fileLines = lf.Split('\n').ToList();
        var searchLines = Normalise(search).Split('\n').ToList();
        if (searchLines.Count > 1 && searchLines[^1].Length == 0)
        {
            searchLines.RemoveAt(searchLines.Count - 1);
        }

        var starts = new List<int>();
        for (var i = 0; i + searchLines.Count <= fileLines.Count; i++)
        {
            var all = true;
            for (var k = 0; k < searchLines.Count && all; k++)
            {
                all = string.Equals(fileLines[i + k].Trim(), searchLines[k].Trim(), StringComparison.Ordinal);
            }

            if (all && searchLines.Any(l => l.Trim().Length > 0))
            {
                starts.Add(i);
            }
        }

        if (starts.Count == 0)
        {
            return ReplaceOutcome.Refused(EditRejectReason.NoMatch, NoMatchDetail(text, search));
        }

        if (starts.Count > 1 && !replaceAll)
        {
            return ReplaceOutcome.Refused(
                EditRejectReason.AmbiguousMatch,
                $"the search text matches {starts.Count} places (lines {Join(starts.Select(s => s + 1))}); add surrounding lines to make it unique, or set replace_all");
        }

        var replacementLines = replace.Length == 0 ? [] : Normalise(replace).Split('\n').ToList();
        var replaceHasTrailingNewline = replacementLines.Count > 1 && replacementLines[^1].Length == 0;
        if (replaceHasTrailingNewline)
        {
            replacementLines.RemoveAt(replacementLines.Count - 1);
        }

        // Apply from the bottom so earlier line numbers stay valid.
        foreach (var start in (replaceAll ? starts : [starts[0]]).OrderByDescending(s => s))
        {
            var fileIndent = LeadingWhitespace(fileLines[start]);
            var searchIndent = LeadingWhitespace(searchLines[0]);
            var reindented = replacementLines.Select(l => Reindent(l, searchIndent, fileIndent)).ToList();
            fileLines.RemoveRange(start, searchLines.Count);
            fileLines.InsertRange(start, reindented);
        }

        var after = string.Join('\n', fileLines);
        if (crlf)
        {
            after = after.Replace("\n", "\r\n", StringComparison.Ordinal);
        }

        return ReplaceOutcome.Done(after);
    }

    private static string Normalise(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string LeadingWhitespace(string line) => line[..(line.Length - line.TrimStart().Length)];

    private static string Reindent(string line, string from, string to)
    {
        if (line.Length == 0 || from == to)
        {
            return line;
        }

        return line.StartsWith(from, StringComparison.Ordinal) ? to + line[from.Length..] : line;
    }

    /// <summary>Start indexes of every occurrence, overlaps included, so an ambiguous search is never resolved by position.</summary>
    private static List<int> IndexesOf(string text, string search)
    {
        var found = new List<int>();
        var index = text.IndexOf(search, StringComparison.Ordinal);
        while (index >= 0)
        {
            found.Add(index);
            index = text.IndexOf(search, index + 1, StringComparison.Ordinal);
        }

        return found;
    }

    private static string AmbiguityDetail(string text, List<int> indexes)
    {
        var lines = indexes.Select(i => text.AsSpan(0, i).Count('\n') + 1).Distinct().ToList();
        return $"the search text occurs {indexes.Count} times (lines {Join(lines)}); add surrounding lines to make it unique, or set replace_all to change every occurrence";
    }

    private static string Join(IEnumerable<int> numbers)
    {
        var list = numbers.ToList();
        var shown = string.Join(", ", list.Take(_maxHintLines));
        return list.Count > _maxHintLines ? shown + ", ..." : shown;
    }

    /// <summary>Names the file line most like the first non-blank search line, so the model can re-read and correct the search.</summary>
    private static string NoMatchDetail(string text, string search)
    {
        var probe = Normalise(search).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        if (probe is null)
        {
            return "the search text does not occur";
        }

        var lines = Normalise(text).Split('\n');
        var best = -1;
        var bestScore = 0.0;
        for (var i = 0; i < lines.Length; i++)
        {
            var candidate = lines[i].Trim();
            if (candidate.Length == 0)
            {
                continue;
            }

            var score = Similarity(probe, candidate);
            if (score > bestScore)
            {
                bestScore = score;
                best = i;
            }
        }

        if (best < 0 || bestScore < 0.6)
        {
            return "the search text does not occur; read the file again and copy the text exactly";
        }

        var shown = lines[best].Trim();
        if (shown.Length > _maxHintText)
        {
            shown = shown[.._maxHintText] + "...";
        }

        return $"the search text does not occur; the closest line is line {best + 1}: {shown}";
    }

    /// <summary>1 minus the normalised Levenshtein distance, on lines short enough to compare cheaply.</summary>
    private static double Similarity(string a, string b)
    {
        const int limit = 400;
        if (a.Length > limit)
        {
            a = a[..limit];
        }

        if (b.Length > limit)
        {
            b = b[..limit];
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return 1.0 - ((double)previous[b.Length] / Math.Max(a.Length, b.Length));
    }
}
