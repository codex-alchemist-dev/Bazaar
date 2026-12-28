using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc.Tests;

/// <summary>The rail view (doc 100 section 4, Rail) headless: rows, sections, selection, accessible names, empty and status lines.</summary>
public sealed class GcListViewHeadlessTests
{
    private static (Window Window, GcListView View) Show(GcListViewModel list, double width = 260, double height = 900)
    {
        var view = new GcListView(list, () => RailFixture.Now);
        var window = new Window { Width = width, Height = height, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, view);
    }

    private static List<string> Texts(Control root) =>
        root.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? string.Empty).ToList();

    [AvaloniaFact]
    public void The_rail_shows_one_row_per_chat_under_its_section_labels()
    {
        var list = RailFixture.Model();
        var (window, view) = Show(list);

        Assert.Equal(10, view.RowViews.Count);
        Assert.Equal(list.Rows.Select(r => r.Title), view.RowViews.Select(r => r.TitleText.Text));
        var texts = Texts(view);
        Assert.Contains("Pinned", texts);
        Assert.Contains("Direct messages", texts);
        Assert.Contains("Groups", texts);
        Assert.Contains("Codex Alchemist", texts);
        Assert.Contains(GcListView.SearchHint, texts);
        Assert.Contains("Charles: Can you approve the staging deploy? The migration ran clean.", texts);
        Assert.Contains("3 min", texts);
        Assert.Contains("yesterday", texts);
        Assert.Contains("99+", texts);
        Assert.DoesNotContain(texts, t => t.Contains(" · ", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public void Only_non_empty_sections_get_a_label()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        list.ApplyRows(RailFixture.Rows().Where(r => r.IsDirectMessage && !r.IsPinned), null);
        var (window, view) = Show(list);

        var texts = Texts(view);
        Assert.Contains("Direct messages", texts);
        Assert.DoesNotContain("Pinned", texts);
        Assert.DoesNotContain("Groups", texts);
        window.Close();
    }

    [AvaloniaFact]
    public void The_selected_row_follows_the_selection()
    {
        var list = RailFixture.Model();
        var (window, view) = Show(list);

        view.Selection.Select(3);
        Dispatcher.UIThread.RunJobs();

        for (var i = 0; i < view.RowViews.Count; i++)
        {
            Assert.Equal(i == 3, view.RowViews[i].IsSelected);
            Assert.Equal(i == 3, view.RowViews[i].Classes.Contains(":selected"));
            Assert.Equal(i == 3, view.RowViews[i].ShowsSelectionBar);
        }

        Assert.Equal("color.state.selected", view.RowViews[3].FillToken);
        window.Close();
    }

    [AvaloniaFact]
    public void Activate_opens_the_selected_chat_and_the_selection_follows_a_chat_opened_elsewhere()
    {
        var opened = new List<Guid>();
        var list = RailFixture.Model(gc => { opened.Add(gc); return new FakeChatViewModel(); });
        var (window, view) = Show(list);

        view.Selection.Select(1);
        view.Selection.Activate();
        Assert.Equal([list.Rows[1].GcId], opened);

        list.Choose(RailFixture.Ops);
        Dispatcher.UIThread.RunJobs();
        var ops = list.Selection.IndexOf(RailFixture.Ops);
        Assert.True(view.RowViews[ops].IsSelected);
        Assert.False(view.RowViews[1].IsSelected);
        window.Close();
    }

    [AvaloniaFact]
    public void A_click_selects_the_row_and_opens_its_chat()
    {
        var opened = new List<Guid>();
        var list = RailFixture.Model(gc => { opened.Add(gc); return new FakeChatViewModel(); });
        var (window, view) = Show(list);
        var row = view.RowViews[2];
        var centre = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;

        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([list.Rows[2].GcId], opened);
        Assert.Equal(2, view.Selection.Selected);
        Assert.True(row.IsSelected);
        window.Close();
    }

    [AvaloniaFact]
    public void The_avatar_and_the_state_dot_have_accessible_names()
    {
        var list = RailFixture.Model();
        var (window, view) = Show(list);
        var charles = view.RowViews[list.Selection.IndexOf(RailFixture.Charles)];
        var mira = view.RowViews[list.Selection.IndexOf(RailFixture.Mira)];
        var general = view.RowViews[list.Selection.IndexOf(RailFixture.General)];

        var names = charles.GetLogicalDescendants().OfType<Control>().Select(AutomationProperties.GetName).Where(n => n is not null).ToList();
        Assert.Contains("Charles", names);
        Assert.Contains("Waiting on you", names);
        Assert.Equal("Waiting on you", AutomationProperties.GetName(Dot(charles)));
        Assert.Equal("Working", AutomationProperties.GetName(Dot(mira)));
        Assert.Equal("Charles, Waiting on you, 2 unread, mentions you, 3 min", AutomationProperties.GetName(charles));
        Assert.Contains("Group", general.GetLogicalDescendants().OfType<Control>().Select(AutomationProperties.GetName));
        Assert.DoesNotContain(general.GetLogicalDescendants().OfType<Border>(), b => b.Name == GcListView.StateDotName);
        window.Close();

        static Border Dot(Control row) => row.GetLogicalDescendants().OfType<Border>().Single(b => b.Name == GcListView.StateDotName);
    }

    [AvaloniaFact]
    public void Unread_rows_are_semibold_with_a_pill_and_a_mention_pill_says_so()
    {
        var list = RailFixture.Model();
        var (window, view) = Show(list);
        var charles = view.RowViews[list.Selection.IndexOf(RailFixture.Charles)];
        var general = view.RowViews[list.Selection.IndexOf(RailFixture.General)];
        var juno = view.RowViews[list.Selection.IndexOf(RailFixture.Juno)];

        Assert.Equal(FontWeight.SemiBold, charles.TitleText.FontWeight);
        Assert.Equal("2 unread, mentions you", AutomationProperties.GetName(Pill(charles)!));
        Assert.Equal("7 unread", AutomationProperties.GetName(Pill(general)!));
        Assert.NotEqual(FontWeight.SemiBold, juno.TitleText.FontWeight);
        Assert.Null(Pill(juno));
        window.Close();

        static Border? Pill(Control row) => row.GetLogicalDescendants().OfType<Border>().SingleOrDefault(b => b.Name == GcListView.PillName);
    }

    [AvaloniaFact]
    public void An_empty_rail_gives_its_purpose_and_the_next_key()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        list.Apply(new GcListReply([], false, null));
        var (window, view) = Show(list);

        var texts = Texts(view);
        Assert.Contains(GcListView.EmptyPurpose, texts);
        Assert.Contains(GcListView.EmptyKeys, texts);
        Assert.DoesNotContain(GcListViewModel.StatusEmpty, texts);
        Assert.Empty(view.RowViews);
        window.Close();
    }

    [AvaloniaFact]
    public void The_status_line_and_heading_follow_the_model()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        var (window, view) = Show(list);

        list.ShowStatus(GcListViewModel.StatusSignedOut);
        list.Heading = "Codex Alchemist";

        var texts = Texts(view);
        Assert.Contains(GcListViewModel.StatusSignedOut, texts);
        Assert.Equal("Codex Alchemist", view.HeadingText.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void New_rows_rebuild_the_rail_while_it_is_shown()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        var (window, view) = Show(list);

        list.ApplyRows(RailFixture.Rows(), null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(10, view.RowViews.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void A_row_built_alone_carries_title_preview_time_and_pill()
    {
        var item = RailFixture.Rows().Single(r => r.GcId == RailFixture.General);

        var row = GcListView.Row(item, RailFixture.Now);

        Assert.Equal("general", row.TitleText.Text);
        Assert.Equal("Mira: Standup notes are up, two items need you", row.SecondaryText?.Text);
        var texts = row.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("9 min", texts);
        Assert.Contains("7", texts);
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"general, 7 unread, 9 min"), AutomationProperties.GetName(row));
    }
}
