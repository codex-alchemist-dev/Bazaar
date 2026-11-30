using System.Text;

namespace Bazaar.Server.CodingEdit;

/// <summary>
/// Search/replace edit (doc 17): replaces the one occurrence of a search string. Zero occurrences and more than one are refused,
/// and a refusal tells the model what to fix (the line numbers of every match, or the closest line). A model's usual slips are
/// forgiven when the result is still unambiguous: line endings (a CRLF file edited with an LF search), trailing whitespace, and
/// indentation (the replacement is re-indented to the file). <c>ReplaceAll</c> replaces every exact occurrence for a rename.
/// </summary>
/// <remarks>
/// The matcher is a ladder: exact first, then line-ending-normalised, then line-trimmed. A fallback applies only when it finds
/// exactly one match, so an ambiguous search is never resolved by position. A repeated edit is refused as
/// <see cref="EditRejectReason.NoMatch"/> once the search text is gone, so it never applies twice.
/// </remarks>
public sealed class SearchReplaceEditTool : IEditTool
{
    private const int _maxHintLines = 10;
    private const int _maxHintText = 160;

    /// <inheritdoc />
    public EditFormat Format => EditFormat.SearchReplace;

    /// <inheritdoc />
    public async Task<EditResult> ApplyAsync(EditRequest request, IWorktreeFiles files, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request is not SearchReplaceEditRequest edit)
        {
            return EditResult.Refused(EditRejectReason.Malformed, request.Path, "the edit does not match the agent's edit format");
        }

        var jail = await PathJail.AuthorizeAsync(files, edit.Path, ct);
        if (!jail.Allowed)
        {
            return EditResult.Refused(jail.Reason!.Value, edit.Path, jail.Detail);
        }

        if (string.IsNullOrEmpty(edit.Search) || edit.Replace is null || !LineText.TryEncode(edit.Replace, out _))
        {
            return EditResult.Refused(EditRejectReason.Malformed, jail.Path, "the search text is empty or the replacement is missing");
        }

        if (string.Equals(edit.Search, edit.Replace, StringComparison.Ordinal))
        {
            return EditResult.Refused(EditRejectReason.Malformed, jail.Path, "the search and replacement text are identical, so nothing would change");
        }

        var before = await files.ReadAsync(jail.Path, ct);
        if (before is null)
        {
            return EditResult.Refused(EditRejectReason.NotFound, jail.Path, "the file does not exist");
        }

        if (!LineText.TryDecode(before.Content, out var text))
        {
            return EditResult.Refused(EditRejectReason.NotText, jail.Path, "the file is not valid UTF-8");
        }

        // 1. Exact.
        var exact = IndexesOf(text, edit.Search);
        if (exact.Count > 0)
        {
            if (exact.Count > 1 && !edit.ReplaceAll)
            {
                return EditResult.Refused(EditRejectReason.AmbiguousMatch, jail.Path, AmbiguityDetail(text, exact));
            }

            var targets = edit.ReplaceAll ? exact : [exact[0]];
            var builder = new StringBuilder(text.Length);
            var cursor = 0;
            foreach (var index in targets)
            {
                builder.Append(text, cursor, index - cursor).Append(edit.Replace);
                cursor = index + edit.Search.Length;
            }

            builder.Append(text, cursor, text.Length - cursor);
            return await CommittedWrite.CommitAsync(files, jail.Path, before, builder.ToString(), ct);
        }

        // 2. Line-based fallback (line endings, trailing whitespace, indentation).
        var crlf = text.Contains("\r\n", StringComparison.Ordinal);
        if (crlf && text.Replace("\r\n", "", StringComparison.Ordinal).Contains('\n'))
        {
            // Mixed line endings: rewriting them would touch lines the edit does not, so only an exact match is allowed.
            return EditResult.Refused(EditRejectReason.NoMatch, jail.Path, NoMatchDetail(text, edit.Search));
        }

        var lf = crlf ? text.Replace("\r\n", "\n", StringComparison.Ordinal) : text;
        var fileLines = lf.Split('\n').ToList();
        var searchLines = Normalise(edit.Search).Split('\n').ToList();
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
            return EditResult.Refused(EditRejectReason.NoMatch, jail.Path, NoMatchDetail(text, edit.Search));
        }

        if (starts.Count > 1 && !edit.ReplaceAll)
        {
            return EditResult.Refused(
                EditRejectReason.AmbiguousMatch,
                jail.Path,
                $"the search text matches {starts.Count} places (lines {Join(starts.Select(s => s + 1))}); add surrounding lines to make it unique, or set replace_all");
        }

        var replacementLines = Normalise(edit.Replace).Split('\n').ToList();
        var replaceHasTrailingNewline = replacementLines.Count > 1 && replacementLines[^1].Length == 0;
        if (replaceHasTrailingNewline)
        {
            replacementLines.RemoveAt(replacementLines.Count - 1);
        }

        // Apply from the bottom so earlier line numbers stay valid.
        foreach (var start in (edit.ReplaceAll ? starts : [starts[0]]).OrderByDescending(s => s))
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

        return await CommittedWrite.CommitAsync(files, jail.Path, before, after, ct);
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
