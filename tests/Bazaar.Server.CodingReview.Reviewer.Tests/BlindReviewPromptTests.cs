using Bazaar.Server.CodingReview.Reviewer;
using Bazaar.Server.Reputation;

namespace Bazaar.Server.CodingReview.Reviewer.Tests;

public sealed class BlindReviewPromptTests
{
    private static readonly AuthorIdentity _author = new("6f9c2c1e-0000-4000-8000-000000000001", "Charles", "Haiku 5.5", "haiku");

    [Fact]
    public void The_prompt_has_no_author_name_even_without_a_packet_builder()
    {
        var text = ReviewPrompt.User(Context());
        var chat = text[text.IndexOf("=== UNTRUSTED CHAT", StringComparison.Ordinal)..text.IndexOf("=== END UNTRUSTED CHAT", StringComparison.Ordinal)];

        Assert.DoesNotContain("Charles", chat, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Dana", chat, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Participant 1: Please add the parser.", text, StringComparison.Ordinal);
        Assert.Contains("Participant 2: ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_packet_builder_scrubs_the_author_name_badge_and_id_from_card_and_chat_text()
    {
        var blind = BlindedText.Build(Context(), new BlindReviewPacketBuilder(), _author);
        var text = ReviewPrompt.User(Context(), blind);

        foreach (var secret in new[] { "Charles", "Haiku 5.5", _author.AgentId, "Dana" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("[redacted]", text, StringComparison.Ordinal);
        Assert.True(blind.Redactions > 0);
    }

    [Fact]
    public void A_name_in_message_text_becomes_that_participants_label()
    {
        var blind = BlindedText.Labelled(Context());

        Assert.Contains("Participant 2: On it, Participant 1. Participant 2 will push soon.", blind.Chat, StringComparison.Ordinal);
        Assert.StartsWith("Participant 1: Please add", blind.Chat, StringComparison.Ordinal);
    }

    private static ReviewContext Context() =>
        new(
            new ReviewPullRequestRef("owner/repo", 7, "base1", "head1"),
            [],
            [],
            new TaskCardSummary(UntrustedText.From(UntrustedTextSource.TaskCard, "Parser by Charles"), UntrustedText.From(UntrustedTextSource.TaskCard, "Charles (Haiku 5.5) owns " + _author.AgentId)),
            new GcThreadExcerpt(
            [
                new GcThreadLine("Dana", UntrustedText.From(UntrustedTextSource.GcThread, "Please add the parser.")),
                new GcThreadLine("Charles", UntrustedText.From(UntrustedTextSource.GcThread, "On it, Dana. Charles will push soon.")),
            ]),
            null,
            false,
            0);
}
