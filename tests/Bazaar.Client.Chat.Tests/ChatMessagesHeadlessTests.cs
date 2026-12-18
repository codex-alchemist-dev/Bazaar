using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Cdax.Testing;
using ISelectable = Bazaar.Client.Focus.ISelectable;

namespace Bazaar.Client.Chat.Tests;

/// <summary>
/// The revamped message list and composer (docs/design/100 section 4, Messages; doc 101 section 1.1) with a real bundled theme: group
/// headers, the member's hue stroke, date separators, own messages, mention chips, keyboard selection and the composer's placeholder.
/// </summary>
public class ChatMessagesHeadlessTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");
    private static readonly Guid _charles = Guid.Parse("0196a6f0-0000-7000-8000-00000000000c");
    private static readonly Guid _mira = Guid.Parse("0196a6f0-0000-7000-8000-00000000000d");
    private static readonly Guid _dom = Guid.Parse("0196a6f0-0000-7000-8000-0000000000d0");
    private static readonly TimeSpan _cet = TimeSpan.FromHours(1);
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 10, 30, 0, _cet);

    [AvaloniaFact]
    public void Only_the_first_message_of_a_group_shows_the_header()
    {
        using var theme = new BundledTheme("void");
        var (window, _, _) = Show(Thread());

        var rows = Rows(window);
        Assert.Equal([1L, 2, 3, 4, 5], rows.Select(r => r.Line!.N));
        Assert.Equal([true, true, false, true, false], rows.Select(r => r.ShowsHeader));
        // One avatar per group; a continuing row keeps its time for hover and selection instead.
        Assert.Equal(3, window.GetVisualDescendants().OfType<ChatAvatar>().Count(a => a.IsEffectivelyVisible));
        Assert.Equal("09:13", rows[2].HoverTime.Text);
        Assert.Equal(0, rows[2].HoverTime.Opacity);
        Assert.Equal(["Yesterday", "Today", null, null, null], rows.Select(r => r.DayLabel));
    }

    [AvaloniaFact]
    public void The_group_stroke_and_the_avatar_ring_take_the_member_hue()
    {
        using var theme = new BundledTheme("void");
        var (window, _, _) = Show(Thread());

        var charles = Rows(window).Where(r => r.Line!.AuthorId == _charles).ToList();
        // The member's one hue (the board and the rail draw the same for this id).
        int hue = Bazaar.Client.Abstractions.MemberHue.IndexOf(_charles);
        Assert.All(charles, r => Assert.Equal(theme.Colour("color.hue." + hue), StrokeColour(r)));
        Assert.Equal("color.hue." + hue, charles[0].Avatar.RingToken);
        var ring = (Border)charles[0].Avatar.Child!;
        Assert.Equal(theme.Colour("color.hue." + hue), ((ISolidColorBrush)ring.BorderBrush!).Color);
        // Another member draws another hue.
        var mira = Rows(window).First(r => r.Line!.AuthorId == _mira);
        Assert.NotEqual(StrokeColour(charles[0]), StrokeColour(mira));
    }

    [AvaloniaFact]
    public void Own_messages_sit_in_a_raised_bubble_and_a_mention_of_the_reader_takes_the_accent_subtle_chip()
    {
        using var theme = new BundledTheme("void");
        var (window, _, _) = Show(Thread());
        var rows = Rows(window);

        // Doc 100 section 4: a raised bubble in a tinted surface for the reader's own messages, a plain surface for others.
        Assert.Equal("color.surface.raised", rows[3].BubbleToken);
        Assert.Null(rows[1].BubbleToken);
        Assert.Null(rows[3].FillToken);
        var bubble = rows[3].Bubble;
        Assert.Equal(theme.Colour("color.surface.raised"), ((ISolidColorBrush)bubble.Background!).Color);
        Assert.Equal(theme.Colour("color.border.default"), ((ISolidColorBrush)bubble.BorderBrush!).Color);
        Assert.Equal(new global::Avalonia.Thickness(1), bubble.BorderThickness);
        Assert.True(bubble.CornerRadius.TopLeft > 0);
        // The text and its mention chips are inside the bubble.
        Assert.Contains(rows[3].Body, bubble.GetVisualDescendants());
        Assert.Null(rows[1].Bubble.Background);
        var toReader = Assert.Single(rows[1].Body.MentionChips);
        Assert.Equal("reader", toReader.Tag);
        Assert.Equal(theme.Colour("color.accent.subtle"), ((ISolidColorBrush)toReader.Background!).Color);
        var toOther = Assert.Single(rows[3].Body.MentionChips);
        Assert.Equal("other", toOther.Tag);
        Assert.NotNull(rows[3].Body.EditedMarker);
        Assert.Null(rows[1].Body.EditedMarker);
    }

    [AvaloniaFact]
    public void Selection_moves_with_the_selectable_and_activating_opens_the_message_actions()
    {
        using var theme = new BundledTheme("void");
        var (window, view, _) = Show(Thread());
        ISelectable selection = view.Selection;
        int changes = 0;
        selection.Changed += (_, _) => changes++;

        Assert.Equal(5, selection.Count);
        Assert.Equal(-1, selection.Selected);
        selection.Select(2);
        Dispatcher.UIThread.RunJobs();

        var rows = Rows(window);
        Assert.Equal(2, selection.Selected);
        Assert.True(changes > 0);
        Assert.True(rows[2].ShowsSelectionBar);
        Assert.Equal("color.state.selected", rows[2].FillToken);
        Assert.Equal(1, rows[2].HoverTime.Opacity);
        Assert.False(rows[1].ShowsSelectionBar);

        selection.Select(3);
        Dispatcher.UIThread.RunJobs();
        Assert.False(rows[2].ShowsSelectionBar);
        Assert.Equal("color.state.selected", rows[3].FillToken);

        selection.Activate();
        Dispatcher.UIThread.RunJobs();
        var actions = view.ActionsFlyout;
        Assert.NotNull(actions);
        Assert.Equal(["Copy text", "Open profile", "Show versions"], actions.Items.OfType<MenuItem>().Select(i => i.Header as string));

        AuthorSelectedEventArgs? opened = null;
        view.AuthorSelected += (_, e) => opened = e;
        actions.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Open profile").RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(_dom, opened?.Line.AuthorId);
        actions.Hide();
    }

    [AvaloniaFact]
    public void The_edited_caption_asks_for_the_versions()
    {
        using var theme = new BundledTheme("void");
        var (window, view, _) = Show(Thread());
        MessageVersionsRequestedEventArgs? asked = null;
        view.VersionsRequested += (_, e) => asked = e;

        var marker = Rows(window)[3].Body.EditedMarker!;
        marker.RaiseEvent(new global::Avalonia.Input.TappedEventArgs(global::Avalonia.Input.InputElement.TappedEvent, null!));

        Assert.Equal(4L, asked?.Line.N);
        Assert.Same(marker, asked?.Anchor);
    }

    [AvaloniaFact]
    public void The_composer_placeholder_carries_the_key_hints()
    {
        using var theme = new BundledTheme("void");
        var (window, view, _) = Show(Thread());
        var draft = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "DraftBox");

        // Doc 100 section 4: "a composer with a placeholder of the key hints". Unfocused it names the key that starts writing.
        Assert.Equal("Press i to write a message", draft.PlaceholderText);
        Assert.Equal("color.border.subtle", view.WellBorderToken);
        view.ChatTitle = "#general";
        Assert.Equal("Press i to write a message", draft.PlaceholderText);
        Assert.Equal("Message draft for #general", global::Avalonia.Automation.AutomationProperties.GetName(draft));

        view.FocusComposer();
        Dispatcher.UIThread.RunJobs();
        Assert.True(draft.IsFocused);
        Assert.Equal("Enter to send, Shift+Enter for a new line, @ to mention someone", draft.PlaceholderText);
        Assert.Equal("color.border.strong", view.WellBorderToken);
    }

    [AvaloniaFact]
    public void A_new_message_inside_the_window_joins_the_group_above_it()
    {
        using var theme = new BundledTheme("void");
        var (window, _, vm) = Show(Thread());

        vm.Lines.Add(Line(6, _dom, "Dom", "09:33", "One more thing.", own: true));
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var last = Rows(window).Single(r => r.Line!.N == 6);
        Assert.False(last.ShowsHeader);
        Assert.Equal("color.surface.raised", last.BubbleToken);
    }

    [AvaloniaFact]
    public void A_negative_group_window_is_taken_as_zero_and_ungroups_every_message()
    {
        using var theme = new BundledTheme("void");
        var (window, view, _) = Show(Thread());

        view.GroupWindow = TimeSpan.FromMinutes(-1);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(TimeSpan.Zero, view.GroupWindow);
        Assert.All(Rows(window), r => Assert.True(r.ShowsHeader));
    }

    [AvaloniaFact]
    public void A_reader_name_set_on_the_view_marks_mentions_of_that_name()
    {
        using var theme = new BundledTheme("void");
        var (window, view, _) = Show(Thread());

        view.ReaderName = "Mira";
        Dispatcher.UIThread.RunJobs();

        var rows = Rows(window);
        Assert.Equal("other", Assert.Single(rows[1].Body.MentionChips).Tag);
        Assert.Equal("reader", Assert.Single(rows[3].Body.MentionChips).Tag);
    }

    [AvaloniaFact]
    public void At_midnight_today_becomes_yesterday_without_a_new_message()
    {
        using var theme = new BundledTheme("void");
        var clock = new FakeClock(_now, TimeZoneInfo.CreateCustomTimeZone("test+1", _cet, "test+1", "test+1"));
        var (window, _, _) = Show(Thread(), clock);
        Assert.Equal("Today", Rows(window)[1].DayLabel);

        clock.Advance(TimeSpan.FromHours(14));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Yesterday", Rows(window)[1].DayLabel);
    }

    [AvaloniaFact]
    public void Loading_the_view_again_wraps_the_send_icon_once()
    {
        using var theme = new BundledTheme("void");
        var (window, view, _) = Show(Thread());
        var send = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SendButton");

        window.Content = null;
        Dispatcher.UIThread.RunJobs();
        window.Content = view;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Single(send.GetVisualDescendants().OfType<global::Bazaar.Client.Icons.Avalonia.BazaarIcon>());
        Assert.Single(send.GetVisualDescendants().OfType<Grid>(), g => g.ClipToBounds);
    }

    // Yesterday: Mira. Today: Charles twice (grouped), Dom twice (own, grouped, the first edited and mentioning Mira).
    internal static IReadOnlyList<ChatLine> Thread() =>
    [
        Line(1, _mira, "Mira [agent]", "17:40", "Pushed the new token sheet.", day: -1) with { Role = "designer", Model = "Haiku 5.5", Cost = "$0.0011" },
        Line(2, _charles, "Charles [agent]", "09:12", "@Dom the composer fix is up for review.") with
        {
            Role = "engineer",
            Model = "Sonnet 5.5",
            Cost = "$0.0042",
            Presence = "working",
            Segments = new ChatTextRuns([new ChatTextSegment("@Dom", true), new ChatTextSegment(" the composer fix is up for review.", false)]),
        },
        Line(3, _charles, "Charles [agent]", "09:13", "It moves the draft into a sunken well.") with { Role = "engineer", Model = "Sonnet 5.5" },
        Line(4, _dom, "Dom", "09:31", "Looks right. @Mira can you check paper?", own: true) with
        {
            Role = "owner",
            Edited = true,
            Segments = new ChatTextRuns([new ChatTextSegment("Looks right. ", false), new ChatTextSegment("@Mira", true), new ChatTextSegment(" can you check paper?", false)]),
        },
        Line(5, _dom, "Dom", "09:32", "Merging after lunch.", own: true) with { Role = "owner" },
    ];

    private static ChatLine Line(long n, Guid author, string name, string time, string text, bool own = false, int day = 0)
    {
        var clock = TimeOnly.ParseExact(time, "HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var at = new DateTimeOffset(_now.Date.AddDays(day) + clock.ToTimeSpan(), _cet);
        return new ChatLine(n, author, name, time, text, false, own) { At = at };
    }

    private static (Window Window, ChatView View, ChatViewModel Vm) Show(IReadOnlyList<ChatLine> lines, TimeProvider? clock = null)
    {
        var transport = new FakeWireTransport();
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "Dom", TimeZoneInfo.Utc);
        var client = new WireClient(transport, transport.Codec, new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "linux-test", DeviceClass = "linux", ClientBuild = "test" }, new FakeClock());
        var vm = new ChatViewModel(new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "Dom"), timeline));
        foreach (var line in lines) vm.Lines.Add(line);
        var view = new ChatView { Clock = clock ?? new FakeClock(_now), DataContext = vm };
        var window = new Window { Content = view, Width = 800, Height = 900 };
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return (window, view, vm);
    }

    private static List<ChatMessageRow> Rows(Window window) =>
        [.. window.GetVisualDescendants().OfType<ChatMessageRow>().Where(r => r.Line is not null).OrderBy(r => r.Line!.N)];

    private static Color StrokeColour(ChatMessageRow row) => ((ISolidColorBrush)row.StrokeBorder.Background!).Color;
}
