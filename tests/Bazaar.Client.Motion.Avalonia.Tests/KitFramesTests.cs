using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Bazaar.Client.Motion.Avalonia.Tests;

/// <summary>
/// Frames of the building blocks with the real bundled themes (doc 101 section 7 "Frames"): a kit sheet per theme with every block,
/// and the notice sheet over a mock window. PNGs are written only when <c>BAZAAR_SCREENSHOT_DIR</c> is set; the non-blank check
/// always runs.
/// </summary>
public class KitFramesTests
{
    private static readonly string[] _people = ["Ada Lovelace", "Charles Babbage", "Grace Hopper", "Alan Turing", "Katherine Johnson", "Linus Pauling"];

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void The_kit_sheet_shows_every_block(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var window = new Window { Width = 1200, Height = 1400, Content = KitSheet() };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Frames.Save(window, "kit-" + themeName);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void The_notice_sheet_sits_over_the_window(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var window = new Window { Width = 1500, Height = 950, Content = MockShell() };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        Dispatcher.UIThread.RunJobs();

        NoticeSheet.Show(window, "Default apps", "Bazaar now handles bazaar: links. To make it the default, open your desktop's settings, choose Default applications and pick Bazaar.");
        var card = (Border)((Grid)NoticeSheet.Current(window)!).Children[1];
        for (var i = 0; i < 40 && card.Opacity < 1; i++)
        {
            Thread.Sleep(20);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        Frames.Save(window, "notice-" + themeName);
        NoticeSheet.Close(window);
        window.Close();
    }

    private static Grid KitSheet()
    {
        var left = Column(
            Section("Type ramp", Stack(
                ThemeVisuals.Display("Create your company"),
                ThemeVisuals.Title("Sign in"),
                ThemeVisuals.Heading("Needs you"),
                ThemeVisuals.Label("Work loop"),
                ThemeVisuals.Body("Body text runs at 14 px and stops at about 72 characters a line, so a wide pane adds margin instead of making lines too long to follow."),
                ThemeVisuals.Caption("Updated 3 min ago"),
                ThemeVisuals.Mono("a1b2c3d   $0.042"))),
            Section("Cards and wells", Stack(
                ThemeVisuals.RaisedCard(Stack(
                    ThemeVisuals.Heading("Build health"),
                    ThemeVisuals.Muted("All checks passed on the last 12 runs."),
                    ThemeVisuals.Well(ThemeVisuals.Mono("dotnet test --project tests/Bazaar.Client.Motion.Avalonia.Tests")))))),
            Section("Keys", Stack(
                Row(ThemeVisuals.KeyChip("j"), ThemeVisuals.KeyChip("g d"), ThemeVisuals.KeyChip("Esc"), ThemeVisuals.KeyChip("Enter")),
                ThemeVisuals.KeyHintLine(("j", "Next"), ("k", "Previous"), ("Enter", "Open"), ("?", "All keys")))),
            Section("Empty state", Pane(ThemeVisuals.EmptyState("Messages in this chat appear here.", "i", "write the first message"))));

        var rows = new StackPanel();
        rows.Children.Add(ThemeVisuals.ListRow("Staging deploy", "Charles asks you to approve it", ThemeVisuals.Avatar("Charles Babbage", 1, 32, isAgent: true), ThemeVisuals.Caption("3 min")));
        var selected = ThemeVisuals.ListRow("Login flow", "Ada moved it to Review", ThemeVisuals.Avatar("Ada Lovelace", 0, 32), ThemeVisuals.Caption("2 h"));
        ThemeVisuals.SetSelected(selected, true);
        rows.Children.Add(selected);
        rows.Children.Add(ThemeVisuals.ListRow("Nightly build", "Last run failed in the server tests", ThemeVisuals.Avatar("Grace Hopper", 2, 32, isAgent: true), ThemeVisuals.StatePill("Failing", PillState.Failing)));
        rows.Children.Add(ThemeVisuals.ListRow("Design review", null, ThemeVisuals.Avatar("Alan Turing", 3, 32), ThemeVisuals.Caption("yesterday")));

        var avatars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        for (var i = 0; i < _people.Length; i++) avatars.Children.Add(ThemeVisuals.Avatar(_people[i], i * 2, 40));
        avatars.Children.Add(ThemeVisuals.Avatar("Charles", 3, 40, isAgent: true));

        var right = Column(
            Section("List rows", Pane(rows, padded: false)),
            Section("Pills", Stack(
                Row(
                    ThemeVisuals.StatePill("Healthy", PillState.Healthy),
                    ThemeVisuals.StatePill("Degraded", PillState.Degraded),
                    ThemeVisuals.StatePill("Failing", PillState.Failing)),
                Row(
                    ThemeVisuals.StatePill("Recovering", PillState.Recovering),
                    ThemeVisuals.StatePill("Frozen", PillState.Frozen),
                    ThemeVisuals.StatePill("No signal", PillState.Unobserved)),
                Row(ThemeVisuals.Pill("Owner", "color.badge.owner"), ThemeVisuals.Pill("Agent", "color.badge.agent"), ThemeVisuals.Pill("System", "color.badge.system")))),
            Section("Avatars", Stack(avatars, ThemeVisuals.Caption("Six people, then an agent: agents are rounded squares."))),
            Section("Member names", Stack(
                ThemeVisuals.Sentence("Charles", 3, "asks you to approve the staging deploy"),
                ThemeVisuals.Sentence("Ada", 0, "moved Login flow to Review"),
                Row(ThemeVisuals.Muted("Assigned to"), ThemeVisuals.MemberName("Grace Hopper", 4)))),
            Section("Buttons", Row(
                ThemeVisuals.Primary(new Button { Content = "Approve" }),
                ThemeVisuals.Secondary(new Button { Content = "Not now" }))));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(32), ColumnSpacing = 48 };
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private static DockPanel MockShell()
    {
        var rail = new StackPanel();
        var header = Stack(ThemeVisuals.Heading("Chats"));
        header.Margin = new Thickness(12, 16, 12, 8);
        rail.Children.Add(header);
        rail.Children.Add(ThemeVisuals.ListRow("Ada Lovelace", "The login flow is ready for review", ThemeVisuals.Avatar("Ada Lovelace", 0, 32), ThemeVisuals.Caption("3 min")));
        var current = ThemeVisuals.ListRow("Release", "Charles: staging is green", ThemeVisuals.Avatar("Charles", 3, 32, isAgent: true), ThemeVisuals.Caption("12 min"));
        ThemeVisuals.SetSelected(current, true);
        rail.Children.Add(current);
        rail.Children.Add(ThemeVisuals.ListRow("Grace Hopper", "Nightly build failed", ThemeVisuals.Avatar("Grace Hopper", 4, 32, isAgent: true), ThemeVisuals.Caption("1 h")));
        var railPane = new Border { Width = 300, Child = rail };
        ThemeBinding.BindBrush(railPane, Border.BackgroundProperty, "color.background.surface");

        var main = Stack(
            ThemeVisuals.Title("Release"),
            ThemeVisuals.Sentence("Charles", 3, "asks you to approve the staging deploy"),
            ThemeVisuals.Body("Staging is green on all checks. The deploy moves the build tagged v0.1.0 to the staging server and keeps the previous build for a quick rollback."),
            ThemeVisuals.KeyHintLine(("a", "Approve"), ("r", "Reply"), ("Esc", "Back")));
        main.Margin = new Thickness(32);

        var dock = new DockPanel();
        DockPanel.SetDock(railPane, Dock.Left);
        dock.Children.Add(railPane);
        dock.Children.Add(main);
        return dock;
    }

    private static StackPanel Column(params Control[] sections)
    {
        var column = new StackPanel { Spacing = 32 };
        foreach (var section in sections) column.Children.Add(section);
        return column;
    }

    private static StackPanel Section(string title, Control content) => Stack(ThemeVisuals.Label(title), content);

    private static StackPanel Stack(params Control[] children)
    {
        var stack = new StackPanel { Spacing = 12 };
        foreach (var child in children) stack.Children.Add(child);
        return stack;
    }

    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var child in children)
        {
            child.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(child);
        }

        return row;
    }

    // A flush pane on the surface colour, as the rail and side panes are (radius 0).
    private static Border Pane(Control child, bool padded = true)
    {
        var pane = new Border { Child = child, Padding = padded ? new Thickness(24) : default };
        ThemeBinding.BindBrush(pane, Border.BackgroundProperty, "color.background.surface");
        return pane;
    }
}
