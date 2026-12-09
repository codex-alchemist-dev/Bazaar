namespace Bazaar.Server.ToolHooks;

/// <summary>
/// Glob matching for the rule language (doc 80 section 6.4a): <c>*</c> matches any run of characters, <c>?</c> exactly one, every other
/// character itself, ordinally. No regular expressions, so a match is bounded by pattern length times value length and never backtracks
/// exponentially.
/// </summary>
public static class GlobMatcher
{
    /// <summary>Longest value a rule looks at. A longer value is handled by the caller (deny and ask rules treat it as a match).</summary>
    public const int MaxValueLength = 4096;

    /// <summary>Longest pattern a rule may hold.</summary>
    public const int MaxPatternLength = 256;

    /// <summary>True when the whole value matches the pattern.</summary>
    public static bool IsMatch(ReadOnlySpan<char> pattern, ReadOnlySpan<char> value)
    {
        int p = 0, v = 0, starP = -1, starV = 0;
        while (v < value.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                starP = p++;
                starV = v;
            }
            else if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == value[v]))
            {
                p++;
                v++;
            }
            else if (starP >= 0)
            {
                p = starP + 1;
                v = ++starV;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }
}
