using Bazaar.Server.Reputation;

namespace Bazaar.Server.CodingReview.Reviewer;

/// <summary>
/// The free text of a review context with the author's identity removed (doc 11, "Review packet"). Chat authors become "Participant N" in order of first
/// appearance, and the change author's id, display name and model badge are scrubbed out of the card and chat text by the packet builder. The diff is not rewritten.
/// </summary>
internal sealed record BlindedText(string CardTitle, string CardSummary, string Chat, int Redactions)
{
    /// <summary>Labels only, no builder: still no author name in the chat.</summary>
    public static BlindedText Labelled(ReviewContext context) => Build(context, null, null);

    /// <summary>Builds the blinded text; <paramref name="builder"/> and <paramref name="author"/> may be null, then only the labels apply.</summary>
    public static BlindedText Build(ReviewContext context, IReviewPacketBuilder? builder, AuthorIdentity? author)
    {
        ArgumentNullException.ThrowIfNull(context);
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = new List<string>();
        foreach (var line in context.GcThread?.Lines ?? [])
        {
            if (!labels.TryGetValue(line.Author, out var label))
            {
                label = "Participant " + (labels.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                labels[line.Author] = label;
            }

            lines.Add(label + ": " + line.Text.Text);
        }

        var title = context.TaskCard?.Title.Text ?? "";
        var summary = context.TaskCard?.Summary.Text ?? "";
        var chat = string.Join("\n", lines);
        // Other participants' names inside message text become their labels too, so a mention does not name the author.
        foreach (var (name, label) in labels.OrderByDescending(l => l.Key.Length))
        {
            chat = ReplaceWord(chat, name, label);
        }

        var redactions = 0;
        if (builder is not null && author is not null)
        {
            (title, var a) = Scrub(builder, author, title);
            (summary, var b) = Scrub(builder, author, summary);
            (chat, var c) = Scrub(builder, author, chat);
            redactions = a + b + c;
        }

        return new BlindedText(title, summary, chat, redactions);
    }

    private static (string Text, int Count) Scrub(IReviewPacketBuilder builder, AuthorIdentity author, string text)
    {
        var result = builder.Build(new ReviewSubject("review", "review", "review", "", text, "", author));
        return (result.Packet.Description, result.RedactionCount);
    }

    private static string ReplaceWord(string text, string name, string label)
    {
        if (string.IsNullOrWhiteSpace(name) || text.Length == 0)
        {
            return text;
        }

        var pattern = @"(?<![\p{L}\p{N}])" + System.Text.RegularExpressions.Regex.Escape(name.Trim()) + @"(?![\p{L}\p{N}])";
        return System.Text.RegularExpressions.Regex.Replace(text, pattern, label, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }
}
