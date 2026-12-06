using System.Text;

namespace Bazaar.Server.IssueFiler;

/// <summary>The shared rules every template follows (doc 70 section 6.8): facts only inside code spans, control characters and comment terminators neutralised, a title cap.</summary>
public static class IssueTemplateText
{
    /// <summary>The longest title.</summary>
    public const int MaxTitleLength = 120;

    /// <summary>The hidden marker line for a fingerprint.</summary>
    public static string Marker(string fingerprint) => "<!-- bazaar-issue-fp: " + Plain(fingerprint) + " -->";

    /// <summary>A code span with nothing that can end it, start a comment, or break the line.</summary>
    public static string Inline(string text) => "`" + Plain(text).Replace('`', '\'') + "`";

    /// <summary>The title, neutralised and shortened to <see cref="MaxTitleLength"/>.</summary>
    public static string Title(string text)
    {
        var plain = Plain(text);
        return plain.Length <= MaxTitleLength ? plain : plain[..(MaxTitleLength - 1)] + "…";
    }

    /// <summary>The "filed automatically" line printed under the marker.</summary>
    public static string FiledLine(string filedBy) =>
        "This issue was filed automatically by " + Inline(filedBy) + ". The content is automated and was redacted.";

    private static string Plain(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            builder.Append(char.IsControl(ch) ? ' ' : ch);
        }

        return builder.ToString().Replace("<!--", "< !--", StringComparison.Ordinal).Replace("-->", "-- >", StringComparison.Ordinal);
    }
}
