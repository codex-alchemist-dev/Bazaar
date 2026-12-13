using System.Text;

namespace Bazaar.Server.Constellation.Memory.Context;

/// <summary>
/// Builds the lexical seed query from an agent's incoming message (docs/design/64-gpu-graph-retrieval.md section 3A.1, PROPOSED
/// amendment). A whole message ANDed as <c>websearch_to_tsquery</c> finds nothing, because a sentence never shares every word with a
/// note. This takes the message's content words and joins them with OR, so <c>ts_rank</c> ranks notes by how many of them (and how
/// rare) they cover. Every term is reduced to lower-case letters and digits (any script), so the result is safe to hand to <c>to_tsquery</c>.
/// </summary>
public static class MemoryLexicalQuery
{
    /// <summary>The most terms one query carries: the longest message cannot make the query unbounded.</summary>
    public const int MaxTerms = 24;

    /// <summary>Shortest term kept, so one- and two-letter fragments do not match everything.</summary>
    public const int MinTermLength = 3;

    // Function words plus chatter that opens a request but names no topic. The English text search configuration drops its own stop
    // words again; this list adds the request filler it keeps ("please", "could", "tonight") so they cannot make unrelated notes match.
    private static readonly HashSet<string> _stop = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "are", "but", "not", "you", "your", "yours", "all", "any", "can", "had", "her", "was", "one", "our", "out",
        "has", "have", "him", "his", "how", "its", "may", "new", "now", "old", "see", "two", "who", "did", "get", "got", "let", "put",
        "say", "she", "too", "use", "that", "this", "with", "from", "they", "them", "then", "than", "there", "these", "those", "what",
        "when", "where", "which", "while", "will", "would", "could", "should", "shall", "about", "after", "again", "also", "been",
        "before", "being", "both", "come", "does", "done", "each", "even", "ever", "every", "here", "into", "just", "like", "make",
        "many", "more", "most", "much", "must", "need", "only", "other", "over", "please", "same", "some", "such", "take", "tell",
        "thanks", "thank", "their", "very", "want", "were", "well", "whom", "whose", "why", "yes", "yet", "hey", "hello", "okay",
        "tonight", "today", "tomorrow", "yesterday", "soon", "later", "again", "something", "anything", "thing", "things",
        "check", "look", "know", "think", "going", "gonna", "able", "help", "start", "starting",
    };

    /// <summary>
    /// The terms of <paramref name="text"/>: lower-cased letter and digit runs of at least <see cref="MinTermLength"/> characters,
    /// without stop words, duplicates removed in first-seen order, at most <see cref="MaxTerms"/>.
    /// </summary>
    public static IReadOnlyList<string> Terms(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var terms = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = new StringBuilder();

        void Flush()
        {
            if (current.Length == 0)
            {
                return;
            }

            string term = current.ToString();
            current.Clear();
            if (term.Length >= MinTermLength && !_stop.Contains(term) && terms.Count < MaxTerms && seen.Add(term))
            {
                terms.Add(term);
            }
        }

        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                current.Append(char.ToLowerInvariant(c));
            }
            else
            {
                Flush();
            }
        }

        Flush();
        return terms;
    }

    /// <summary>
    /// The <c>to_tsquery</c> text for <paramref name="text"/>: its terms joined with <c>|</c>, or <see langword="null"/> when the
    /// message holds no content word (the caller then runs no lexical query).
    /// </summary>
    public static string? Build(string? text)
    {
        IReadOnlyList<string> terms = Terms(text);
        return terms.Count == 0 ? null : string.Join(" | ", terms);
    }
}
