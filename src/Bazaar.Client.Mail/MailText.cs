using System.Globalization;
using System.Text;

namespace Bazaar.Client.Mail;

/// <summary>
/// Cleans untrusted mail text before a pane shows it (doc 22). The result has no control characters, no invisible or bidirectional
/// format characters (so a name cannot be visually reordered), no unpaired surrogates, and is never longer than the cap. The
/// output is for a plain text control only: nothing here parses or escapes markup, so a view must never treat it as markup,
/// a link or a command.
/// </summary>
public static class MailText
{
    /// <summary>The mark that ends a text that was cut at its cap.</summary>
    public const char Ellipsis = '\u2026';

    /// <summary>Caps, in UTF-16 units, per field kind.</summary>
    public const int MaxAddress = 320;
    public const int MaxSubject = 300;
    public const int MaxBody = 20_000;
    public const int MaxDetail = 1_000;
    public const int MaxUrl = 2_048;
    public const int MaxToken = 64;
    public const int MaxDomain = 253;

    /// <summary>Row and list caps. A longer list shows the first part and counts the rest.</summary>
    public const int MaxMessages = 200;
    public const int MaxItems = 500;
    public const int MaxLinksPerMessage = 20;
    public const int MaxRecipients = 100;
    public const int MaxRows = 20;
    public const int MaxTopDomains = 10;
    public const int MaxReasonCodes = 16;

    /// <summary>
    /// Cleans <paramref name="text"/>. A single-line result turns every line break into a space. A multi-line result keeps line
    /// breaks as <c>\n</c> and turns tabs into spaces. Null becomes the empty string.
    /// </summary>
    public static string Clean(string? text, int maxLength, bool multiline = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 2);
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(text.Length, maxLength));
        var cut = false;

        // Cleaning never lengthens text, so a text within the cap is never cut; a longer one leaves room for the mark.
        var limit = text.Length <= maxLength ? maxLength : maxLength - 1;
        var previousWasReturn = false;
        foreach (var rune in text.EnumerateRunes())
        {
            var isLineBreak = rune.Value is '\n' or '\r' or 0x85 or 0x2028 or 0x2029;
            var wasReturn = previousWasReturn;
            previousWasReturn = rune.Value == '\r';
            if (isLineBreak && rune.Value == '\n' && wasReturn)
            {
                continue;
            }

            Rune? replacement = null;
            if (isLineBreak)
            {
                replacement = multiline ? new Rune('\n') : new Rune(' ');
            }
            else if (rune.Value == '\t')
            {
                replacement = new Rune(' ');
            }
            else if (IsDropped(rune))
            {
                continue;
            }

            var kept = replacement ?? rune;
            if (builder.Length + kept.Utf16SequenceLength > limit)
            {
                cut = true;
                break;
            }

            builder.Append(kept);
        }

        if (cut)
        {
            builder.Append(Ellipsis);
        }

        return builder.ToString();
    }

    private static bool IsDropped(Rune rune)
    {
        if (rune.Value == 0xFFFD)
        {
            return true;
        }

        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control
            or UnicodeCategory.Format
            or UnicodeCategory.Surrogate
            or UnicodeCategory.PrivateUse
            or UnicodeCategory.OtherNotAssigned
            or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator;
    }

    /// <summary>The time as a stable, unambiguous text: <c>2026-11-30 09:15 UTC</c>.</summary>
    public static string Time(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
