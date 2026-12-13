using Bazaar.Client.Chat.Abstractions;

namespace Bazaar.Client.Chat.Attachments.Tests;

public class ChatAttachmentDisplayTests
{
    [Fact]
    public void A_task_shows_its_frozen_title_and_column()
    {
        var chip = ChatAttachmentDisplay.Describe(new ChatAttachment("task", "6f0c1e7a-1111-4a5b-9c3d-000000000001", """{"title":"Fix login","state":"in_progress"}"""));

        Assert.Equal(("Card", "Fix login", "In progress", 3), (chip.Caption, chip.Title, chip.StateLabel, chip.StateHue));
    }

    [Theory]
    [InlineData("https://github.com/acme/app/pull/12", "acme/app #12")]
    [InlineData("https://gitlab.example/group/app/-/merge_requests/4", "group/app #4")]
    public void A_pr_link_reads_owner_repo_and_number(string url, string title)
    {
        var chip = ChatAttachmentDisplay.Describe(new ChatAttachment("pr", url));

        Assert.Equal(title, chip.Title);
        Assert.Equal(url, chip.Link!.AbsoluteUri);
    }

    [Fact]
    public void A_pr_that_is_not_https_gets_no_link()
    {
        var chip = ChatAttachmentDisplay.Describe(new ChatAttachment("pr", "http://github.com/a/b/pull/1"));

        Assert.Null(chip.Link);
    }

    [Fact]
    public void A_vault_doc_uses_its_title_or_the_file_name_and_keeps_the_path()
    {
        var titled = ChatAttachmentDisplay.Describe(new ChatAttachment("vault_doc", "projects/demo/objective.md", """{"title":"Ship the demo"}"""));
        var bare = ChatAttachmentDisplay.Describe(new ChatAttachment("vault_doc", "projects/demo/objective.md"));

        Assert.Equal(("Ship the demo", "projects/demo/objective.md"), (titled.Title, titled.VaultPath));
        Assert.Equal("objective", bare.Title);
    }

    [Fact]
    public void A_small_image_blob_is_a_thumbnail_and_other_blobs_are_files_with_type_and_size()
    {
        var image = ChatAttachmentDisplay.Describe(new ChatAttachment("blob", "ab", """{"mediaType":"image/png","size":2048}"""));
        var big = ChatAttachmentDisplay.Describe(new ChatAttachment("blob", "cd", """{"mediaType":"image/png","size":9000000}"""));
        var pdf = ChatAttachmentDisplay.Describe(new ChatAttachment("blob", "ef", """{"mediaType":"application/pdf","size":1300000}"""));

        Assert.True(image.IsImage);
        Assert.Equal("2 KB", image.Detail);
        Assert.False(big.IsImage);
        Assert.Equal(("File", "PDF", "1.2 MB"), (pdf.Caption, pdf.Title, pdf.Detail));
    }

    [Fact]
    public void A_file_chip_shows_the_file_name_from_the_snapshot_with_type_and_size()
    {
        var file = ChatAttachmentDisplay.Describe(new ChatAttachment("blob", "ef", """{"mediaType":"application/pdf","size":1300000,"name":"budget.pdf"}"""));

        Assert.Equal(("File", "budget.pdf", "PDF · 1.2 MB"), (file.Caption, file.Title, file.Detail));
    }

    [Fact]
    public void A_bad_snapshot_or_an_unknown_kind_still_gets_a_chip()
    {
        var broken = ChatAttachmentDisplay.Describe(new ChatAttachment("task", "6f0c1e7a-1111", "not json"));
        var unknown = ChatAttachmentDisplay.Describe(new ChatAttachment("sketch", "s1"));

        Assert.Equal("6f0c1e7a", broken.Title);
        Assert.Equal(("sketch", "s1"), (unknown.Caption, unknown.Title));
    }

    [Fact]
    public void The_card_filter_matches_every_word_and_puts_done_cards_last()
    {
        var cards = new List<CardChoice>
        {
            new(Guid.NewGuid(), "Fix login page", "done"),
            new(Guid.NewGuid(), "Login rate limit", "ready"),
            new(Guid.NewGuid(), "Write docs", "backlog"),
        };

        Assert.Equal(["Login rate limit", "Fix login page"], CardChoices.Filter(cards, "login").Select(c => c.Title));
        Assert.Equal(["Fix login page"], CardChoices.Filter(cards, "LOGIN fix").Select(c => c.Title));
        Assert.Equal(3, CardChoices.Filter(cards, " ").Count);
    }

    [Fact]
    public void A_vault_preview_matches_the_exact_path_only()
    {
        const string json = """{"cards":[{"path":"projects/other/objective.md","gist":"wrong"},{"path":"projects/demo/objective.md","gist":"Ship the demo by Friday."}]}""";

        Assert.Equal("Ship the demo by Friday.", HttpVaultDocPreviewSource.Match(json, "/projects/demo/objective.md"));
        Assert.Null(HttpVaultDocPreviewSource.Match(json, "projects/demo/plan.md"));
        Assert.Null(HttpVaultDocPreviewSource.Match("oops", "x"));
    }
}
