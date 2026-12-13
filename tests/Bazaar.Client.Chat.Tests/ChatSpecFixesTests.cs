using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;
using Bazaar.Client.Motion.Avalonia;
using Cdax.Testing;

namespace Bazaar.Client.Chat.Tests;

/// <summary>
/// The chat brought back to the written spec: the "edited" marker opens the history (doc 27 item 1), the group window comes from the
/// setting (item 2), days are the viewer's across a daylight saving change (item 3), one member hue, no invented role badge, plain status
/// words, and the frames of the chat with an edited message's history open.
/// </summary>
public sealed class ChatSpecFixesTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");
    private static readonly Guid _dom = Guid.Parse("0196a6f0-0000-7000-8000-000000000011");
    private static readonly Guid _charles = Guid.Parse("0196a6f0-0000-7000-8000-000000000012");
    private static readonly Guid _mira = Guid.Parse("0196a6f0-0000-7000-8000-000000000013");
    private static readonly Guid _edited = Guid.Parse("0196a6f0-0000-7000-8000-000000000101");
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 10, 30, 0, TimeSpan.Zero);

    // A zone with daylight saving like central Europe: UTC+1, UTC+2 from the last Sunday of March 02:00 to the last Sunday of October 03:00.
    private static readonly TimeZoneInfo _europe = TimeZoneInfo.CreateCustomTimeZone(
        "Test/Europe",
        TimeSpan.FromHours(1),
        "Test Europe",
        "Test Europe",
        "Test Europe Summer",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                new DateTime(2000, 1, 1),
                new DateTime(2099, 12, 31),
                TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday)),
        ]);

    [AvaloniaFact]
    public async Task The_edited_marker_opens_every_version_oldest_first_with_its_time()
    {
        using var theme = new BundledTheme("void");
        var history = new FakeHistory(History(3));
        var (window, view) = Show(new ConfiguredChatViewFactory(ChatViewFactory.Instance, history, null));

        var row = Row(window, 4);
        row.Body.EditedMarker!.RaiseEvent(new TappedEventArgs(InputElement.TappedEvent, null!));
        await Settle(history.Pending, window);

        Assert.Equal((_gc, _edited), history.Asked);
        var sheet = view.Versions;
        Assert.NotNull(sheet);
        Assert.True(sheet.IsVisible && sheet.IsEffectivelyVisible);
        Assert.Contains(sheet, window.GetVisualDescendants());
        Assert.Null(sheet.Note);
        Assert.Equal([1, 2, 3], sheet.Versions.Select(v => v.VersionNo));
        Assert.Equal(["Yesterday 17:05", "Today 09:31", "Today 09:40"], sheet.TimeLabels);
        // Every version's full text is on the sheet; nothing is merged or dropped (append-only, doc 01).
        var texts = sheet.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Looks right.", texts);
        Assert.Contains("Looks right. @Mira can you check?", texts);
        Assert.Contains("Looks right. @Mira can you check paper?", texts);
        Assert.Contains("Current version", texts);
        Assert.Contains(NoticeSheet.ModalClass, sheet.Classes);

        // Esc closes it and the chat is whole again.
        sheet.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();
        Assert.True(sheet.IsClosed);
        Assert.Null(view.Versions);
        Assert.DoesNotContain(sheet, window.GetVisualDescendants());
    }

    [AvaloniaFact]
    public async Task Show_versions_in_the_message_actions_opens_the_same_history()
    {
        using var theme = new BundledTheme("void");
        var history = new FakeHistory(History(2));
        var (window, view) = Show(new ConfiguredChatViewFactory(ChatViewFactory.Instance, history, null));

        view.Selection.Select(3);
        view.Selection.Activate();
        Dispatcher.UIThread.RunJobs();
        view.ActionsFlyout!.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Show versions")
            .RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        view.ActionsFlyout?.Hide();
        await Settle(history.Pending, window);

        Assert.Equal(2, view.Versions!.Versions.Count);
    }

    [AvaloniaTheory]
    [InlineData(false, MessageVersionsSheet.NoHistoryText)]
    [InlineData(true, MessageVersionsSheet.FailedText)]
    public async Task A_missing_or_failed_history_says_so_in_the_sheet(bool fail, string note)
    {
        using var theme = new BundledTheme("void");
        var history = new FakeHistory(null) { Fail = fail };
        var (window, view) = Show(new ConfiguredChatViewFactory(ChatViewFactory.Instance, history, null));

        Row(window, 4).Body.EditedMarker!.RaiseEvent(new TappedEventArgs(InputElement.TappedEvent, null!));
        await Settle(history.Pending, window);

        Assert.Equal(note, view.Versions!.Note);
        Assert.Empty(view.Versions.Versions);
    }

    [AvaloniaFact]
    public async Task Any_failure_of_the_history_source_shows_the_failed_note()
    {
        using var theme = new BundledTheme("void");
        // A client disposed at sign-out is not on any list of expected failures; the sheet still says what happened.
        var history = new FakeHistory(null) { Error = new ObjectDisposedException("HttpClient") };
        var (window, view) = Show(new ConfiguredChatViewFactory(ChatViewFactory.Instance, history, null));

        Row(window, 4).Body.EditedMarker!.RaiseEvent(new TappedEventArgs(InputElement.TappedEvent, null!));
        await Settle(history.Pending, window);

        Assert.Equal(MessageVersionsSheet.FailedText, view.Versions!.Note);
    }

    [AvaloniaFact]
    public void The_group_window_comes_from_the_setting_the_head_reads()
    {
        using var theme = new BundledTheme("void");
        // Charles writes at 09:12 and 09:13: one group at the default 5 minutes, two with a setting of 0.
        var (window, view) = Show(new ConfiguredChatViewFactory(ChatViewFactory.Instance, null, () => ChatGroupWindow.Parse("0")));

        Assert.Equal(TimeSpan.Zero, view.GroupWindow);
        Assert.True(Row(window, 3).ShowsHeader);

        var (defaultWindow, defaultView) = Show(new ConfiguredChatViewFactory(ChatViewFactory.Instance, null, null));
        Assert.Equal(ChatGroupWindow.Default, defaultView.GroupWindow);
        Assert.False(Row(defaultWindow, 3).ShowsHeader);
    }

    [Theory]
    [InlineData(null, 5)]
    [InlineData("", 5)]
    [InlineData("12", 12)]
    [InlineData(" 0 ", 0)]
    [InlineData("-3", 5)]
    [InlineData("five", 5)]
    public void The_group_window_setting_parses_whole_minutes_with_a_safe_default(string? stored, int minutes)
    {
        Assert.Equal("client.gc.group_window_min", ChatGroupWindow.Key);
        Assert.Equal(TimeSpan.FromMinutes(minutes), ChatGroupWindow.Parse(stored));
        Assert.Equal(ChatGroupWindow.DefaultText, ChatGroupWindow.DefaultMinutes.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Date_separators_use_the_viewer_zone_across_a_daylight_saving_change()
    {
        // 25 Oct 2026 is the day the test zone falls back from UTC+2 to UTC+1 at 03:00. The reader looks at 23:30 that evening (UTC+1).
        var now = new DateTimeOffset(2026, 10, 25, 22, 30, 0, TimeSpan.Zero);
        var lines = new[]
        {
            // 23:50 on Saturday 24 Oct local (UTC+2), stored as UTC.
            Line(1, _charles, new DateTimeOffset(2026, 10, 24, 21, 50, 0, TimeSpan.Zero)),
            // 20 minutes later: 00:10 on Sunday 25 Oct local, still the same UTC day. A new local day opens a group.
            Line(2, _charles, new DateTimeOffset(2026, 10, 24, 22, 10, 0, TimeSpan.Zero)),
            // Two minutes later, in the same group.
            Line(3, _charles, new DateTimeOffset(2026, 10, 24, 22, 12, 0, TimeSpan.Zero)),
        };

        var shapes = ChatGrouping.Shape(lines, now, ChatGroupWindow.Default, _europe);

        Assert.Equal(["Yesterday", "Today", null], shapes.Select(s => s.DayLabel));
        Assert.Equal([true, true, false], shapes.Select(s => s.StartsGroup));
        // Without the zone the UTC times fall on one UTC day and the change is missed: the zone is what makes the days the reader's.
        Assert.Equal(["Yesterday", null, null], ChatGrouping.Shape(lines, now, ChatGroupWindow.Default).Select(s => s.DayLabel));
    }

    [AvaloniaFact]
    public void The_view_reads_days_in_its_clock_zone()
    {
        using var theme = new BundledTheme("void");
        var now = new DateTimeOffset(2026, 10, 25, 22, 30, 0, TimeSpan.Zero);
        var (window, _) = Show(
            ChatViewFactory.Instance,
            [Line(1, _charles, new DateTimeOffset(2026, 10, 24, 21, 50, 0, TimeSpan.Zero)), Line(2, _charles, new DateTimeOffset(2026, 10, 24, 22, 10, 0, TimeSpan.Zero))],
            new FakeClock(now, _europe));

        Assert.Equal("Yesterday", Row(window, 1).DayLabel);
        Assert.Equal("Today", Row(window, 2).DayLabel);
    }

    [Fact]
    public void Midnight_is_counted_in_real_time_on_a_25_hour_day()
    {
        // 00:30 local on 25 Oct (UTC+2); the next local midnight is 26 Oct 00:00 at UTC+1, 24.5 real hours away (the wall clock says 23.5).
        var clock = new FakeClock(new DateTimeOffset(2026, 10, 24, 22, 30, 0, TimeSpan.Zero), _europe);

        Assert.Equal(TimeSpan.FromHours(24.5), ChatView.UntilMidnight(clock));
        Assert.Equal(TimeSpan.FromHours(13.5), ChatView.UntilMidnight(new FakeClock(_now)));
    }

    [AvaloniaFact]
    public void An_agent_with_no_role_shows_no_role_badge_and_every_row_takes_the_member_hue()
    {
        using var theme = new BundledTheme("void");
        var (window, _) = Show(ChatViewFactory.Instance, [Line(1, _mira, _now.AddMinutes(-5)) with { Author = "Mira [agent]", Model = "Haiku 5.5" }]);

        var row = Row(window, 1);
        // The model badge stays; no role badge is made up for the agent (no doc names one).
        Assert.Equal(["Haiku 5.5"], window.GetVisualDescendants().OfType<ChatRoleBadge>().Select(b => b.Text));
        Assert.True(row.Avatar.IsAgent);
        int hue = MemberHue.IndexOf(_mira);
        Assert.Equal(ThemeVisuals.HueToken(hue), row.StrokeToken);
        Assert.Equal(ThemeVisuals.HueToken(hue), row.Avatar.RingToken);
    }

    [Fact]
    public void The_member_hue_is_stable_and_spread_over_the_twelve_hues()
    {
        // Golden values: the rule must not drift, or a person's colour would change between releases.
        Assert.Equal(7, MemberHue.IndexOf(_charles));
        Assert.Equal(4, MemberHue.IndexOf(_mira));
        Assert.Equal(5, MemberHue.IndexOf(Guid.Parse("0196a6f0-0000-7000-8000-000000000599", CultureInfo.InvariantCulture)));
        Assert.Equal(MemberHue.IndexOf(_charles), MemberHue.IndexOf(Guid.Parse(_charles.ToString())));
        var ids = Enumerable.Range(0, 600).Select(i => new Guid(i, 0x1234, 0x7000, 0x80, 0, 0, 0, 0, 0, 0, (byte)i)).ToList();
        var counts = ids.GroupBy(MemberHue.IndexOf).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(12, counts.Count);
        Assert.All(counts.Keys, k => Assert.InRange(k, 0, MemberHue.Count - 1));
        Assert.All(counts.Values, c => Assert.InRange(c, 20, 80));
    }

    [Theory]
    [InlineData(ChatLinkState.Connecting, null, "Connecting")]
    [InlineData(ChatLinkState.Live, null, "Connected")]
    [InlineData(ChatLinkState.Closed, null, "Disconnected")]
    [InlineData(ChatLinkState.Stopped, WireClientStopReason.UpgradeRequired, "This version of Bazaar is too old for the server. Update the app to keep chatting.")]
    [InlineData(ChatLinkState.Stopped, WireClientStopReason.AuthFailed, "The server refused your sign-in, or it has expired. Sign in again to keep chatting.")]
    [InlineData(ChatLinkState.Stopped, WireClientStopReason.Revoked, "This device was signed out by the server. Sign in again to keep chatting.")]
    public void The_status_is_plain_words_and_a_stop_says_what_to_do(ChatLinkState link, WireClientStopReason? reason, string words)
    {
        Assert.Equal(words, GcChatSession.StatusText(link, reason));
    }

    [AvaloniaFact]
    public void The_chat_leaves_routine_connection_states_to_the_status_bar()
    {
        using var theme = new BundledTheme("void");
        var (window, view) = Show(ChatViewFactory.Instance);
        var vm = (ChatViewModel)view.DataContext!;
        vm.Refresh();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Connecting", vm.Status);
        Assert.False(vm.ShowsStatus);
        Assert.False(window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "StatusLine").IsVisible);
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public async Task Frames_of_the_chat_and_of_an_edited_message_history(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var history = new FakeHistory(History(3));
        var (window, view) = Show(new ConfiguredChatViewFactory(ChatViewFactory.Instance, history, null), width: 900, height: 950);
        view.ChatTitle = "#general";
        Frames.Save(window, "chat-" + themeName);

        Row(window, 4).Body.EditedMarker!.RaiseEvent(new TappedEventArgs(InputElement.TappedEvent, null!));
        await Settle(history.Pending, window);
        Assert.Equal(3, view.Versions!.Versions.Count);
        Frames.Save(window, "chat-" + themeName + "-edit-history");
        window.Close();
    }

    private static MessageHistory History(int count)
    {
        string[] texts = ["Looks right.", "Looks right. @Mira can you check?", "Looks right. @Mira can you check paper?"];
        DateTimeOffset[] times = [_now.AddDays(-1).Date.AddHours(17).AddMinutes(5), _now.Date.AddHours(9).AddMinutes(31), _now.Date.AddHours(9).AddMinutes(40)];
        var versions = Enumerable.Range(0, count).Select(i => new MessageVersion(i + 1, texts[i], new DateTimeOffset(times[i].DateTime, TimeSpan.Zero), _dom)).Reverse().ToList();
        return new MessageHistory(_gc, _edited, versions);
    }

    private static ChatLine Line(long n, Guid author, DateTimeOffset at, string text = "A message.", bool own = false) =>
        new(n, author, author == _dom ? "Dom" : "Charles [agent]", at.ToString("HH:mm", CultureInfo.InvariantCulture), text, false, own) { At = at, GcId = _gc };

    // Mira yesterday; Charles twice today (09:12, 09:13); Dom's own edited message (09:40) and a second one.
    private static IReadOnlyList<ChatLine> Thread() =>
    [
        Line(1, _mira, _now.AddDays(-1).Date.AddHours(17).AddMinutes(40), "Pushed the new token sheet.") with { Author = "Mira [agent]", Role = "designer", Model = "Haiku 5.5", Cost = "$0.0011" },
        Line(2, _charles, _now.Date.AddHours(9).AddMinutes(12), "The composer fix is up for review.") with { Role = "engineer", Model = "Sonnet 5.5", Cost = "$0.0042", Presence = "working" },
        Line(3, _charles, _now.Date.AddHours(9).AddMinutes(13), "It moves the draft into a sunken well.") with { Role = "engineer", Model = "Sonnet 5.5" },
        Line(4, _dom, _now.Date.AddHours(9).AddMinutes(40), "Looks right. @Mira can you check paper?", own: true) with
        {
            Role = "owner",
            Edited = true,
            MessageId = _edited,
            Segments = new ChatTextRuns([new ChatTextSegment("Looks right. ", false), new ChatTextSegment("@Mira", true), new ChatTextSegment(" can you check paper?", false)]),
        },
        Line(5, _dom, _now.Date.AddHours(9).AddMinutes(41), "Merging after lunch.", own: true) with { Role = "owner" },
    ];

    private static (Window Window, ChatView View) Show(IChatViewFactory factory, IReadOnlyList<ChatLine>? lines = null, TimeProvider? clock = null, double width = 800, double height = 900)
    {
        var transport = new FakeWireTransport();
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "Dom", TimeZoneInfo.Utc);
        var client = new WireClient(transport, transport.Codec, new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "linux-test", DeviceClass = "linux", ClientBuild = "test" }, new FakeClock());
        var vm = new ChatViewModel(new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "Dom"), timeline));
        foreach (var line in lines ?? Thread()) vm.Lines.Add(line);
        var view = (ChatView)factory.Create(vm);
        view.Clock = clock ?? new FakeClock(_now);
        // The chat is a pane: it sits on the surface step, flush.
        var pane = new Border { Child = view };
        ThemeBinding.BindBrush(pane, Border.BackgroundProperty, "color.background.surface");
        var window = new Window { Content = pane, Width = width, Height = height };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return (window, view);
    }

    private static async Task Settle(Task pending, Window window)
    {
        await pending;
        for (int i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static ChatMessageRow Row(Window window, long n) =>
        window.GetVisualDescendants().OfType<ChatMessageRow>().Single(r => r.Line?.N == n);

    private sealed class FakeHistory(MessageHistory? history) : IMessageHistorySource
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Fail { get; init; }

        public Exception? Error { get; init; }

        public (Guid Gc, Guid Message)? Asked { get; private set; }

        public Task Pending => _done.Task;

        public async Task<MessageHistory?> GetHistoryAsync(Guid gcId, Guid messageId, CancellationToken cancellationToken)
        {
            Asked = (gcId, messageId);
            await Task.Yield();
            _done.TrySetResult();
            if (Error is not null) throw Error;
            if (Fail) throw new HttpRequestException("offline");
            return history;
        }
    }
}
