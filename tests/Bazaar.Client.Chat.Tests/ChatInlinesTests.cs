namespace Bazaar.Client.Chat.Tests;

/// <summary>Code spans and machine ids are picked out of message text so the view sets them in mono (doc 101 section 1.1).</summary>
public class ChatInlinesTests
{
    [Fact]
    public void Backtick_spans_become_code_without_the_backticks()
    {
        var runs = ChatInlines.Split("Run `dotnet test` before you push.");

        Assert.Equal(
            [new ChatInline("Run ", ChatInlineKind.Text), new ChatInline("dotnet test", ChatInlineKind.Code), new ChatInline(" before you push.", ChatInlineKind.Text)],
            runs);
    }

    [Fact]
    public void Hashes_and_guids_are_ids_but_words_and_years_are_not()
    {
        var runs = ChatInlines.Split("Fixed in a1b2c3d for 0196a6f0-0000-7000-8000-000000000001, not in 2026 or the facade.");

        Assert.Equal(["a1b2c3d", "0196a6f0-0000-7000-8000-000000000001"], runs.Where(r => r.Kind == ChatInlineKind.Id).Select(r => r.Text));
        Assert.Equal("Fixed in a1b2c3d for 0196a6f0-0000-7000-8000-000000000001, not in 2026 or the facade.", string.Concat(runs.Select(r => r.Text)));
    }

    [Fact]
    public void An_unmatched_backtick_stays_as_written_and_plain_text_is_one_run()
    {
        Assert.Equal([new ChatInline("it's a `quote", ChatInlineKind.Text)], ChatInlines.Split("it's a `quote"));
        Assert.Equal([new ChatInline("On it.", ChatInlineKind.Text)], ChatInlines.Split("On it."));
        Assert.Empty(ChatInlines.Split(""));
        Assert.Empty(ChatInlines.Split(null));
    }

    [Fact]
    public void A_mention_names_the_reader_ignoring_case_and_the_at_sign()
    {
        Assert.True(ChatMessageText.NamesReader("@Dom", "dom"));
        Assert.False(ChatMessageText.NamesReader("@Charles", "Dom"));
        Assert.False(ChatMessageText.NamesReader("@Dom", null));
    }
}
