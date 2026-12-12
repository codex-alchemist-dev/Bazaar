using System.Text.RegularExpressions;

namespace Bazaar.RyuseiFuda.Anchor;

/// <summary>
/// The lexical drift test (docs/design/93, section 9 [PROPOSED]): a window of messages has drifted when it holds enough words to judge
/// and none of them is a significant word of a pinned objective. Words are letters or digits, four or more, lower-cased, with a fixed
/// stop-word list removed. It decides nothing but a sentence of context.
/// </summary>
internal static partial class DriftDetector
{
    private static readonly HashSet<string> _stop = new(StringComparer.Ordinal)
    {
        "that", "this", "with", "from", "have", "will", "your", "about", "there", "their", "they", "them", "then", "than", "what",
        "when", "where", "which", "while", "would", "could", "should", "been", "were", "just", "like", "also", "into", "some", "more",
        "very", "much", "only", "over", "such", "each", "does", "done", "okay", "yeah", "thanks", "thank", "please",
    };

    [GeneratedRegex(@"[\p{L}\p{N}]{4,}")]
    private static partial Regex WordPattern();

    /// <summary>The significant words of a text.</summary>
    public static HashSet<string> Words(string text)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in WordPattern().Matches(text))
        {
            var word = match.Value.ToLowerInvariant();
            if (!_stop.Contains(word))
            {
                words.Add(word);
            }
        }

        return words;
    }

    /// <summary>True when the messages are enough to judge and share no word with the anchor terms.</summary>
    public static bool HasDrifted(IReadOnlyList<string> messages, IReadOnlySet<string> anchorTerms, int minMessages, int minWords)
    {
        if (anchorTerms.Count == 0 || messages.Count < Math.Max(1, minMessages))
        {
            return false;
        }

        var total = 0;
        foreach (var message in messages)
        {
            var words = Words(message);
            if (words.Overlaps(anchorTerms))
            {
                return false;
            }

            total += words.Count;
        }

        return total >= minWords;
    }
}
