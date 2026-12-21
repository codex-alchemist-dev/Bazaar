using Bazaar.Client.RyuseiFuda.Panes;
using static Bazaar.Client.RyuseiFuda.Avalonia.Tests.BoardFixture;

namespace Bazaar.Client.RyuseiFuda.Avalonia.Tests;

/// <summary>The board pane model's optional display fields (doc 100 section 4 "Board"): owner, age, attachments and pull request.</summary>
public class KanbanPaneDisplayFieldsTests
{
    [Fact]
    public void Display_fields_are_read_onto_the_card()
    {
        var pane = Pane(Cards(Card(1, "Paper pass", "review", (Mira, "Mira Okafor", 6), TimeSpan.FromDays(2), attachments: 3, pr: (2838, "merged"))));

        var card = Assert.Single(pane.Columns.Single(c => c.Name == "Review").Cards);
        Assert.Equal(new KanbanCardOwner(Guid.Parse(Mira), "Mira Okafor", 6), card.Owner);
        Assert.Equal(Now - TimeSpan.FromDays(2), card.CreatedAt);
        Assert.Equal(3, card.AttachmentCount);
        Assert.Equal(new KanbanCardPullRequest(2838, "merged"), card.PullRequest);
        Assert.Equal(Now, pane.Clock.GetUtcNow());
    }

    [Fact]
    public void A_card_without_display_fields_keeps_the_defaults()
    {
        var pane = Pane(Cards(Card(1, "Plain", "backlog")));

        var card = Assert.Single(pane.Columns[0].Cards);
        Assert.Null(card.Owner);
        Assert.Null(card.CreatedAt);
        Assert.Equal(0, card.AttachmentCount);
        Assert.Null(card.PullRequest);
        Assert.False(card.IsBlocked);
    }

    [Fact]
    public void An_owner_without_a_name_or_hue_has_no_name_and_a_hue_from_its_id()
    {
        var owner = Guid.Parse(Juno);
        var pane = Pane($$"""{"cards":[{"id":"{{Id(1)}}","title":"T","state":"ready","ownerAgentId":"{{owner}}"}]}""");

        var card = Assert.Single(pane.Columns[1].Cards);
        Assert.Null(card.Owner!.Name);
        // The same hue the chat and the rail draw for this member (doc 101 section 1.1).
        Assert.Equal(Bazaar.Client.Abstractions.MemberHue.IndexOf(owner), card.Owner.Hue);
    }

    [Fact]
    public void Malformed_display_fields_are_left_out_and_the_card_stays()
    {
        var pane = Pane($$$"""
            {"cards":[{"id":"{{{Id(1)}}}","title":"T","state":"done","ownerAgentId":"{{{Charles}}}","ownerName":7,"ownerHue":-2,
            "createdAt":"yesterday","attachmentCount":"two","pullRequest":{"number":12,"state":"approved"}}]}
            """);

        var card = Assert.Single(pane.Columns[4].Cards);
        Assert.Equal(0, pane.SkippedTaskCount);
        Assert.Null(card.Owner!.Name);
        Assert.InRange(card.Owner.Hue, 0, 11);
        Assert.Null(card.CreatedAt);
        Assert.Equal(0, card.AttachmentCount);
        Assert.Null(card.PullRequest);
    }

    [Fact]
    public void A_pull_request_state_is_read_in_any_case()
    {
        var pane = Pane(Cards(Card(1, "T", "review", pr: (42, "MERGED"))));

        Assert.Equal(new KanbanCardPullRequest(42, "merged"), Assert.Single(pane.Columns[3].Cards).PullRequest);
    }

    [Fact]
    public void Two_cards_with_one_id_keep_their_own_titles()
    {
        var pane = Pane("""
            {"cards":[{"id":"0196a6f0-0000-7000-8000-000000000001","title":"Schema","state":"ready"},
            {"id":"0196a6f0-0000-7000-8000-000000000001","title":"Docs","state":"done"}]}
            """);

        Assert.Equal("Schema", Assert.Single(pane.Columns[1].Cards).Title);
        Assert.Equal("Docs", Assert.Single(pane.Columns[4].Cards).Title);
    }

    [Fact]
    public void Blocked_marking_still_comes_from_the_board_with_display_fields_present()
    {
        var pane = Pane(Cards(Card(1, "Held", "in_progress", (Charles, "Charles", 0), TimeSpan.FromHours(3), blockedBy: "Schema")));

        var card = Assert.Single(pane.Columns[2].Cards);
        Assert.True(card.IsBlocked);
        Assert.Equal("Charles", card.Owner!.Name);
    }
}
