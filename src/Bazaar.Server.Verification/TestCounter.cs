using System.Text.RegularExpressions;

namespace Bazaar.Server.Verification;

/// <summary>
/// Static test count for xUnit sources: one per <c>[Fact]</c>, and per <c>[Theory]</c> one per
/// <c>[InlineData]</c> row that follows it (at least one). Deterministic and needs no build, so base and head compare cleanly.
/// </summary>
public static partial class TestCounter
{
    /// <summary>
    /// Number of places in <paramref name="source"/> where a test can skip itself: attribute <c>Skip =</c> and the runtime
    /// <c>Assert.Skip</c>, <c>Assert.SkipWhen</c> and <c>Assert.SkipUnless</c> calls. A runtime skip passes without proving
    /// anything, so the gate compares this count between base and head and fails on a rise.
    /// </summary>
    public static int CountSkips(string source) => SkipSite().Count(source);

    public static int Count(string source)
    {
        var markers = TestAttribute().Matches(source);
        var total = 0;
        for (var i = 0; i < markers.Count; i++)
        {
            if (markers[i].Groups["kind"].Value == "Fact")
            {
                total++;
                continue;
            }

            var start = markers[i].Index + markers[i].Length;
            var end = i + 1 < markers.Count ? markers[i + 1].Index : source.Length;
            total += Math.Max(1, InlineRow().Count(source[start..end]));
        }

        return total;
    }

    [GeneratedRegex(@"^\s*\[\s*(?<kind>Fact|Theory)\b", RegexOptions.Multiline)]
    private static partial Regex TestAttribute();

    [GeneratedRegex(@"\[\s*InlineData\b")]
    private static partial Regex InlineRow();

    [GeneratedRegex(@"\bAssert\.Skip(?:When|Unless)?\s*\(|\bSkip\s*=(?!=)")]
    private static partial Regex SkipSite();
}
