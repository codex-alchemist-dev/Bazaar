using System.Globalization;
using System.Text.RegularExpressions;

namespace Bazaar.Server.CodingReview.Sources;

/// <summary>Splits a unified patch into hunks. A line that starts with <c>@@</c> opens one; the file header before the first is dropped.</summary>
internal static partial class PatchHunks
{
    [GeneratedRegex(@"^@@ -(?<old>\d+)(?:,\d+)? \+(?<new>\d+)(?:,\d+)? @@", RegexOptions.CultureInvariant)]
    private static partial Regex Header();

    /// <summary>The hunks of <paramref name="patch"/> in order; empty for a binary or empty patch.</summary>
    public static IReadOnlyList<DiffHunk> Split(string patch)
    {
        var hunks = new List<DiffHunk>();
        if (string.IsNullOrEmpty(patch))
        {
            return hunks;
        }

        int oldStart = 0, newStart = 0;
        var body = new System.Text.StringBuilder();
        var open = false;
        foreach (var line in patch.Split('\n'))
        {
            var m = Header().Match(line);
            if (m.Success)
            {
                if (open)
                {
                    hunks.Add(new DiffHunk(oldStart, newStart, UntrustedText.From(UntrustedTextSource.Diff, body.ToString().TrimEnd('\n'))));
                    body.Clear();
                }

                oldStart = int.Parse(m.Groups["old"].Value, CultureInfo.InvariantCulture);
                newStart = int.Parse(m.Groups["new"].Value, CultureInfo.InvariantCulture);
                open = true;
            }

            if (open)
            {
                body.Append(line).Append('\n');
            }
        }

        if (open)
        {
            hunks.Add(new DiffHunk(oldStart, newStart, UntrustedText.From(UntrustedTextSource.Diff, body.ToString().TrimEnd('\n'))));
        }

        return hunks;
    }
}
