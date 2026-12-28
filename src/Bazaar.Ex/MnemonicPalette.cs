using Bazaar.Client.Commands.Fuzzy;
using Bazaar.Localisation;

namespace Bazaar.Ex;

/// <summary>
/// Fuzzy filter for the palette's mnemonic list. Pure and head-neutral: the view hands in the rows it shows and the typed query.
/// An empty query returns every row in listing order, with the commands run most recently first. Otherwise rows rank by how the query
/// matches: a mnemonic prefix first (a row's aliases count as its mnemonics), then a title or keyword prefix, then a subsequence match over
/// the mnemonics, title and keywords. Inside a rank the recently run commands come first (doc 27: "subsequence fuzzy match, recency
/// boost, no network"). Matching folds Unicode to NFC and ignores case and diacritics (doc 49 section 2), so "regl" finds "Réglages".
/// Remaining ties keep listing order, so results are stable.
/// </summary>
public static class MnemonicPalette
{
    private const int _mnemonicPrefixRank = 0;
    private const int _titlePrefixRank = 1;
    private const int _subsequenceRank = 2;

    public static IReadOnlyList<MnemonicListRow> Filter(IEnumerable<MnemonicListRow> rows, string query) => Filter(rows, query, []);

    /// <summary>As <see cref="Filter(IEnumerable{MnemonicListRow}, string)"/>, with <paramref name="recent"/> (command ids, most recent first) boosted.</summary>
    public static IReadOnlyList<MnemonicListRow> Filter(IEnumerable<MnemonicListRow> rows, string query, IReadOnlyList<string> recent)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(recent);

        var ordered = rows.ToList();
        var needle = TextFold.Fold(query.Trim());
        int Recency(MnemonicListRow row)
        {
            var at = -1;
            for (var i = 0; i < recent.Count && at < 0; i++)
            {
                at = string.Equals(recent[i], row.CommandId, StringComparison.Ordinal) ? i : -1;
            }

            return at < 0 ? int.MaxValue : at;
        }

        return ordered
            .Select((row, index) => (row, index, rank: needle.Length == 0 ? 0 : Rank(row, needle)))
            .Where(item => item.rank is not null)
            .OrderBy(item => item.rank)
            .ThenBy(item => Recency(item.row))
            .ThenBy(item => item.index)
            .Select(item => item.row)
            .ToList();
    }

    private static int? Rank(MnemonicListRow row, string needle)
    {
        var mnemonics = row.Aliases.Prepend(row.Mnemonic).Select(m => TextFold.Fold(m.Trim())).ToList();
        var title = TextFold.Fold(row.Title);
        var keywords = row.Keywords.Select(TextFold.Fold).ToList();
        if (mnemonics.Any(m => m.StartsWith(needle, StringComparison.Ordinal)))
        {
            return _mnemonicPrefixRank;
        }

        if (title.StartsWith(needle, StringComparison.Ordinal) || keywords.Any(k => k.StartsWith(needle, StringComparison.Ordinal)))
        {
            return _titlePrefixRank;
        }

        var haystack = string.Join(' ', mnemonics.Append(title).Concat(keywords));
        return FuzzyCore.IsSubsequence(needle, haystack, skipMissingSymbols: true) ? _subsequenceRank : null;
    }
}
