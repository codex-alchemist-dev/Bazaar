using System.Text.RegularExpressions;

namespace Bazaar.Client.Chat;

/// <summary>What a run of message text is, for the view's type: words, a code span or a machine id.</summary>
public enum ChatInlineKind
{
    /// <summary>Plain words, in the body face.</summary>
    Text,

    /// <summary>A code span written between backticks, shown in mono without the backticks.</summary>
    Code,

    /// <summary>A machine value (a commit hash, a GUID), shown in mono (doc 101 section 1.1: machine values in mono only).</summary>
    Id,
}

/// <summary>One run of message text.</summary>
/// <param name="Text">The characters to draw.</param>
/// <param name="Kind">How to draw them.</param>
public sealed record ChatInline(string Text, ChatInlineKind Kind);

/// <summary>
/// Splits plain message text into words, code spans and ids, so a view sets code and machine values in mono and words in the body face.
/// A code span is text between single backticks on one line; an unmatched backtick stays as written. An id is a GUID or a hexadecimal
/// hash of 7 to 40 characters with at least one digit and one letter. Pure.
/// </summary>
public static partial class ChatInlines
{
    /// <summary>The runs of <paramref name="text"/>, in order. Adjacent words are one run; an empty text gives no runs.</summary>
    public static IReadOnlyList<ChatInline> Split(string? text)
    {
        var runs = new List<ChatInline>();
        if (string.IsNullOrEmpty(text)) return runs;

        int at = 0;
        foreach (Match code in CodeSpan().Matches(text))
        {
            AddWords(runs, text[at..code.Index]);
            runs.Add(new ChatInline(code.Groups[1].Value, ChatInlineKind.Code));
            at = code.Index + code.Length;
        }

        AddWords(runs, text[at..]);
        return runs;
    }

    // Words with the ids picked out of them.
    private static void AddWords(List<ChatInline> runs, string words)
    {
        int at = 0;
        foreach (Match id in Id().Matches(words))
        {
            if (!IsId(id.Value)) continue;
            Add(runs, words[at..id.Index], ChatInlineKind.Text);
            runs.Add(new ChatInline(id.Value, ChatInlineKind.Id));
            at = id.Index + id.Length;
        }

        Add(runs, words[at..], ChatInlineKind.Text);
    }

    private static void Add(List<ChatInline> runs, string text, ChatInlineKind kind)
    {
        if (text.Length == 0) return;
        if (runs.Count > 0 && runs[^1].Kind == kind && kind == ChatInlineKind.Text)
        {
            runs[^1] = runs[^1] with { Text = runs[^1].Text + text };
            return;
        }

        runs.Add(new ChatInline(text, kind));
    }

    // A GUID always counts; a bare hex word needs a digit and a letter, so "deadline" and "2026" stay words.
    private static bool IsId(string value) =>
        value.Contains('-', StringComparison.Ordinal)
        || (value.Any(char.IsAsciiDigit) && value.Any(char.IsAsciiLetter));

    [GeneratedRegex("`([^`\\r\\n]+)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"\b(?:[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|[0-9a-f]{7,40})\b")]
    private static partial Regex Id();
}
