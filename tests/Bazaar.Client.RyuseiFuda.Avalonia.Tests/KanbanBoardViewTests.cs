using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.RyuseiFuda.Panes;
using static Bazaar.Client.RyuseiFuda.Avalonia.Tests.BoardFixture;

namespace Bazaar.Client.RyuseiFuda.Avalonia.Tests;

/// <summary>The board (doc 100 section 4 "Board", doc 101 section 1.1): lanes, cards, selection and empty states, with a real theme.</summary>
public class KanbanBoardViewTests
{
    [AvaloniaFact]
    public void Each_lane_header_shows_its_card_count_beside_the_name()
    {
        using var theme = new BundledTheme("void");
        var (window, board) = Show(Pane(Realistic()));

        var counts = board.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains(KanbanBoardView.LaneCountClass)).Select(t => t.Text).ToList();
        Assert.Equal(["4", "2", "3", "2", "3"], counts);
        Assert.Contains(board.GetLogicalDescendants().OfType<StackPanel>(), p => AutomationProperties.GetName(p) == "Ready, 2 cards");

        // The count sits on the same line as the lane name, to its right.
        var name = board.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "Ready");
        var count = (TextBlock)((StackPanel)name.Parent!).Children[1];
        var namePoint = name.TranslatePoint(default, window)!.Value;
        var countPoint = count.TranslatePoint(default, window)!.Value;
        Assert.True(countPoint.X > namePoint.X + name.Bounds.Width - 1, "The count is not beside the name.");
        Assert.True(Math.Abs((countPoint.Y + (count.Bounds.Height / 2)) - (namePoint.Y + (name.Bounds.Height / 2))) < 2, "The count is not on the name's line.");
        window.Close();
    }

    [AvaloniaFact]
    public void A_card_stripe_takes_the_owner_hue_and_an_unowned_card_stays_neutral()
    {
        using var theme = new BundledTheme("graphite");
        var (window, board) = Show(Pane(Cards(
            Card(1, "Owned", "ready", (Mira, "Mira Okafor", 5), TimeSpan.FromDays(1)),
            Card(2, "Nobody's", "ready"))));

        var owned = Stripe(board, "Owned");
        var unowned = Stripe(board, "Nobody's");
        Assert.Equal(KanbanBoardView.CardStripeWidth, owned.Width);
        Assert.Equal(theme.Colour(ThemeVisuals.HueToken(5)), ((ISolidColorBrush)owned.Background!).Color);
        Assert.Equal(theme.Colour("color.border.strong"), ((ISolidColorBrush)unowned.Background!).Color);
        // The owner's avatar carries the same hue in its ring, with the owner's name as its accessible name.
        var avatar = board.GetLogicalDescendants().OfType<Border>().Single(b => AutomationProperties.GetName(b) == "Mira Okafor");
        Assert.Equal(theme.Colour(ThemeVisuals.HueToken(5)), ((ISolidColorBrush)avatar.BorderBrush!).Color);
        window.Close();
    }

    [AvaloniaFact]
    public void A_blocked_card_shows_the_Blocked_pill_with_its_word()
    {
        using var theme = new BundledTheme("void");
        var (window, board) = Show(Pane(Cards(Card(1, "Schema", "ready", blockedBy: "Other"), Card(2, "Free", "ready"))));

        var pill = board.GetLogicalDescendants().OfType<Border>().Single(b => AutomationProperties.GetName(b) == "Blocked");
        Assert.Contains(pill.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Blocked");
        Assert.Contains(board.GetLogicalDescendants().OfType<Border>(), b => AutomationProperties.GetName(b) == "Schema, blocked");
        Assert.Single(board.GetLogicalDescendants().OfType<Border>(), b => AutomationProperties.GetName(b) == "Blocked");
        window.Close();
    }

    [AvaloniaFact]
    public void The_meta_row_shows_age_attachments_and_the_pull_request()
    {
        using var theme = new BundledTheme("void");
        var (window, board) = Show(Pane(Cards(
            Card(1, "Paper pass", "in_progress", (Mira, "Mira Okafor", 5), TimeSpan.FromDays(3), attachments: 2, pr: (2838, "open")))));

        var texts = board.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("3 d", texts);
        Assert.Contains("2", texts);
        var number = board.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "#2838");
        Assert.Contains(board.GetLogicalDescendants().OfType<Control>(), c => AutomationProperties.GetName(c) == "2 attachments");
        Assert.Contains(board.GetLogicalDescendants().OfType<Control>(), c => AutomationProperties.GetName(c) == "Pull request #2838 is open");
        // Ids are machine values: the pull request number is in the mono family.
        Assert.Contains("JetBrains Mono", number.FontFamily.ToString(), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Selection_moves_in_reading_order_and_the_ring_follows()
    {
        using var theme = new BundledTheme("void");
        var (window, board) = Show(Pane(Cards(
            Card(1, "A first", "backlog"),
            Card(2, "B second", "backlog"),
            Card(3, "C third", "ready"))));
        var selection = board.Selection;
        var changes = 0;
        selection.Changed += (_, _) => changes++;

        Assert.Equal(3, selection.Count);
        Assert.Equal(-1, selection.Selected);
        Assert.Empty(VisibleRings(board));

        selection.Select(1);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Id(2), board.Cards.SelectedCardId);
        var ring = Assert.Single(VisibleRings(board));
        Assert.Equal(theme.Colour("color.focus.ring"), ((ISolidColorBrush)ring.BorderBrush!).Color);
        Assert.Equal(2, ring.BorderThickness.Left);
        // The ring sits outside the card by the ring offset, around the card that is selected.
        var face = Face(board, "B second");
        Assert.Equal(-4, ring.Margin.Left);
        Assert.Same(face.Parent, ring.Parent);

        // j past the end of a lane goes on to the next lane, and the ring moves with it.
        selection.Select(2);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Id(3), board.Cards.SelectedCardId);
        Assert.Equal(1, board.Cards.SelectedLane);
        Assert.Same(Face(board, "C third").Parent, Assert.Single(VisibleRings(board)).Parent);
        Assert.Equal(2, changes);
        window.Close();
    }

    [AvaloniaFact]
    public void Lane_moves_keep_the_row_and_skip_empty_lanes()
    {
        using var theme = new BundledTheme("void");
        var (window, board) = Show(Pane(Cards(
            Card(1, "A", "backlog"),
            Card(2, "B", "backlog"),
            Card(3, "C", "in_progress"),
            Card(4, "D", "in_progress"))));
        var cards = board.Cards;

        Assert.True(cards.MoveLane(1));
        Assert.Equal(Id(1), cards.SelectedCardId);

        cards.Select(cards.IndexOf(Id(2)));
        Assert.True(cards.MoveLane(1));
        // Ready is empty, so the move lands in In progress on the same row.
        Assert.Equal(Id(4), cards.SelectedCardId);
        Assert.False(cards.MoveLane(1));
        Assert.True(cards.MoveLane(-1));
        Assert.Equal(Id(2), cards.SelectedCardId);
        window.Close();
    }

    [AvaloniaFact]
    public void Activate_reports_the_selected_card_and_a_click_selects()
    {
        using var theme = new BundledTheme("void");
        var (window, board) = Show(Pane(Cards(Card(1, "A", "backlog"), Card(2, "B", "ready"))));
        Guid? activated = null;
        board.Cards.Activated += (_, id) => activated = id;

        board.Selection.Activate();
        Assert.Null(activated);

        board.Selection.Select(1);
        board.Selection.Activate();
        Assert.Equal(Id(2), activated);
        window.Close();
    }

    [AvaloniaFact]
    public void An_empty_lane_says_No_cards_and_an_empty_board_names_the_key_that_adds_one()
    {
        using var theme = new BundledTheme("void");
        var (window, board) = Show(Pane(Cards(Card(1, "Only", "ready"))));
        var captions = board.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Text == KanbanBoardView.EmptyLaneText).ToList();
        Assert.Equal(4, captions.Count);
        Assert.All(captions, c => Assert.Equal(theme.Colour("color.text.muted"), ((ISolidColorBrush)c.Foreground!).Color));
        Assert.DoesNotContain(board.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == KanbanBoardView.EmptyBoardText);
        window.Close();

        var (emptyWindow, empty) = Show(Pane(Cards()));
        var texts = empty.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains(KanbanBoardView.EmptyBoardText, texts);
        Assert.Contains(KanbanBoardCommandsPaneModule.Commands.Single(c => c.Id == KanbanBoardCommandsPaneModule.PinCommandId).Mnemonic, texts);
        Assert.Equal(5, texts.Count(t => t == KanbanBoardView.EmptyLaneText));
        Assert.Equal(0, empty.Selection.Count);
        emptyWindow.Close();
    }

    [AvaloniaFact]
    public void Lanes_are_280_wide_with_the_medium_gap_and_scroll_sideways_when_the_pane_is_narrow()
    {
        using var theme = new BundledTheme("void");
        var (window, board) = Show(Pane(Realistic()), width: 900);

        var headers = board.GetLogicalDescendants().OfType<TextBlock>()
            .Where(t => t.Text is "Backlog" or "Ready" or "In progress" or "Review" or "Done")
            .Select(t => t.TranslatePoint(default, board)!.Value.X)
            .ToList();
        Assert.Equal(5, headers.Count);
        for (var k = 1; k < headers.Count; k++) Assert.Equal(KanbanBoardView.LaneWidth + 12, headers[k] - headers[k - 1], 0.5);
        Assert.True(board.Scroll.Extent.Width > board.Scroll.Viewport.Width, "The lanes do not scroll sideways at 900 px.");

        // Selecting a card in the last lane brings it into view.
        board.Selection.Select(board.Selection.Count - 1);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.True(board.Scroll.Offset.X > 0, "The selected card in Done was not scrolled into view.");
        window.Close();
    }

    [AvaloniaFact]
    public void An_owner_without_a_name_keeps_the_hue_stripe_and_shows_no_avatar()
    {
        using var theme = new BundledTheme("void");
        var (window, board) = Show(Pane($$"""{"cards":[{"id":"{{Id(1)}}","title":"Unnamed","state":"ready","ownerAgentId":"{{Juno}}","ownerHue":9}]}"""));

        Assert.Equal(theme.Colour(ThemeVisuals.HueToken(9)), ((ISolidColorBrush)Stripe(board, "Unnamed").Background!).Color);
        Assert.Equal("Unnamed, owned by an agent", AutomationProperties.GetName(Face(board, "Unnamed")));
        Assert.DoesNotContain(board.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "A");
        window.Close();
    }

    [AvaloniaFact]
    public void The_compact_card_keeps_no_padding_after_a_theme_switch()
    {
        using var theme = new BundledTheme("void");
        var (window, board) = Show(Pane(Cards(Card(1, "Plain", "ready"))));
        using (new BundledTheme("paper"))
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(default, Face(board, "Plain").Padding);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void A_title_wraps_to_two_lines_at_most()
    {
        using var theme = new BundledTheme("void");
        var (window, board) = Show(Pane(Cards(Card(1, string.Join(' ', Enumerable.Repeat("long words wrap here", 12)), "ready"))));

        var title = board.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text!.StartsWith("long words", StringComparison.Ordinal));
        Assert.Equal(2, title.MaxLines);
        Assert.True(title.Bounds.Height < title.FontSize * 3.2, $"The title is {title.Bounds.Height} px tall.");
        window.Close();
    }

    [Theory]
    [InlineData(0.5, "now")]
    [InlineData(12, "12 min")]
    [InlineData(5 * 60, "5 h")]
    [InlineData(3 * 24 * 60, "3 d")]
    [InlineData(-10, "now")]
    public void Age_reads_in_short_words(double minutes, string expected) =>
        Assert.Equal(expected, KanbanBoardView.Age(Now - TimeSpan.FromMinutes(minutes), Now));

    [AvaloniaFact]
    public void Find_returns_the_board_inside_a_titled_pane_view()
    {
        var board = new KanbanBoardView(Pane(Cards()));
        var paneView = Bazaar.Client.Panes.Avalonia.AvaloniaPaneViews.WithTitle("Board", board);

        Assert.Same(board, KanbanBoardView.Find(paneView));
        Assert.Null(KanbanBoardView.Find(new Border()));
    }

    internal static (Window Window, KanbanBoardView Board) Show(KanbanPaneViewModel pane, double width = 1400, double height = 900)
    {
        var board = new KanbanBoardView(pane);
        var window = new Window { Width = width, Height = height, Content = board };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return (window, board);
    }

    private static Border Face(KanbanBoardView board, string title) =>
        board.GetLogicalDescendants().OfType<Border>().Single(b => AutomationProperties.GetName(b)?.StartsWith(title, StringComparison.Ordinal) == true);

    private static Border Stripe(KanbanBoardView board, string title) =>
        Face(board, title).GetLogicalDescendants().OfType<Border>().Single(b => b.Classes.Contains(KanbanBoardView.StripeClass));

    private static List<Border> VisibleRings(KanbanBoardView board) =>
        board.GetLogicalDescendants().OfType<Border>().Where(b => b.Name == KanbanBoardView.RingName && b.IsVisible).ToList();
}
