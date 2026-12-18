using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Contracts.Wire;
using Cdax.Testing;

namespace Bazaar.Client.Chat.Tests;

/// <summary>
/// The chat view's phone profile (doc 101 section 6.1; doc 93 "Desktop and phone split"): the same view, placed in phone UI
/// (<see cref="ThemeVisuals.IsPhoneProperty"/>, which the phone shell sets), reads the phone type tokens, keeps its controls at 48 dp,
/// shows no hover fill and no key hints. The avatar and the "edited" caption keep their drawn size but answer touches over 48 dp, and the
/// versions sheet's close button and the mention rows are 48 dp too. Outside phone UI it is the desktop chat, unchanged.
/// </summary>
public class ChatPhoneProfileTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");
    private static readonly Guid _charles = Guid.Parse("0196a6f0-0000-7000-8000-00000000000c");
    private static readonly Guid _dom = Guid.Parse("0196a6f0-0000-7000-8000-0000000000d0");
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 10, 30, 0, TimeSpan.Zero);

    private static double Number(string token) => (double)Application.Current!.FindResource("Bazaar." + token)!;

    [AvaloniaFact]
    public void Outside_the_phone_the_chat_keeps_the_desktop_profile()
    {
        using var theme = new BundledTheme("void");
        var (window, host, view) = Show();

        Assert.False(view.IsPhone);
        Assert.Equal(ChatView.IdlePlaceholder, view.DraftBox.PlaceholderText);
        Assert.Equal("Send (Enter)", ToolTip.GetTip(view.SendButton));
        Assert.Equal(0, view.SendButton.MinHeight);
        var row = Rows(window)[0];
        Assert.Equal(Number("font.size.body"), row.Body.FontSize);
        Assert.True(double.IsNaN(row.Body.LineHeight));
        Assert.Equal(Number("font.size.body"), view.DraftBox.FontSize);
        Assert.Equal(Number("font.size.caption"), Header(row, "09:12").FontSize);
        _ = host;
        window.Close();
    }

    [AvaloniaFact]
    public void In_phone_ui_the_chat_reads_the_phone_tokens_and_drops_the_key_hints()
    {
        using var theme = new BundledTheme("paper");
        var (window, host, view) = Show();

        ThemeVisuals.SetIsPhone(host, true);
        Dispatcher.UIThread.RunJobs();

        Assert.True(view.IsPhone);
        Assert.Equal(ChatView.PhonePlaceholder, view.DraftBox.PlaceholderText);
        Assert.Null(ToolTip.GetTip(view.SendButton));
        Assert.Equal(ThemeVisuals.PhoneMinTarget, view.SendButton.MinHeight);
        Assert.Equal(ThemeVisuals.PhoneMinTarget, view.SendButton.MinWidth);
        Assert.Equal(ThemeVisuals.PhoneMinTarget, view.DraftBox.MinHeight);
        Assert.Equal(global::Avalonia.Layout.VerticalAlignment.Center, view.DraftBox.VerticalContentAlignment);
        var row = Rows(window)[0];
        Assert.Equal(Number("font.size.phone.body"), row.Body.FontSize);
        Assert.Equal(Number("font.lineheight.phone.body"), row.Body.LineHeight);
        Assert.Equal(Number("font.size.phone.body"), view.DraftBox.FontSize);
        Assert.Equal(Number("font.size.phone.body"), Header(row, "Charles").FontSize);
        Assert.Equal(Number("font.size.phone.small"), Header(row, "09:12").FontSize);
        Assert.Equal(Number("font.size.phone.small"), Header(row, "agent").FontSize);

        // Focus does not bring the desktop key hints in.
        view.FocusComposer();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ChatView.PhonePlaceholder, view.DraftBox.PlaceholderText);
        window.Close();
    }

    [AvaloniaFact]
    public void Leaving_phone_ui_restores_the_desktop_profile()
    {
        using var theme = new BundledTheme("void");
        var (window, host, view) = Show();
        ThemeVisuals.SetIsPhone(host, true);
        Dispatcher.UIThread.RunJobs();

        ThemeVisuals.SetIsPhone(host, false);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(ChatView.IdlePlaceholder, view.DraftBox.PlaceholderText);
        Assert.Equal("Send (Enter)", ToolTip.GetTip(view.SendButton));
        Assert.Equal(0, view.SendButton.MinHeight);
        Assert.Equal(Number("font.size.body"), Rows(window)[0].Body.FontSize);
        window.Close();
    }

    [AvaloniaFact]
    public void A_phone_row_shows_no_hover_fill()
    {
        using var theme = new BundledTheme("void");
        var (window, host, _) = Show();
        var row = Rows(window)[0];
        var centre = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;

        window.MouseMove(centre);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("color.state.hover", row.FillToken);

        // A touch leaves the pointer over the row; the phone draws no hover, so nothing stays lit after a tap.
        ThemeVisuals.SetIsPhone(host, true);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(row.FillToken);
        window.Close();
    }

    [AvaloniaFact]
    public void Outside_the_phone_the_avatar_and_the_edited_caption_keep_their_desktop_size()
    {
        using var theme = new BundledTheme("void");
        var (window, _, view) = Show();
        var row = Rows(window)[0];

        // The avatar is drawn at 32 px and its tap target is the avatar itself, at the same place.
        Assert.Equal(new Size(ChatAvatar.AvatarSize, ChatAvatar.AvatarSize), row.Avatar.Bounds.Size);
        Assert.Equal(row.Avatar.Bounds.Size, row.AvatarTarget.Bounds.Size);
        Assert.Equal(new Point(0, 0), row.Avatar.Bounds.Position);

        // The "edited" caption is a caption, and its target is the caption's own size.
        var edited = Rows(window)[2].Body;
        Assert.Equal(Number("font.size.caption"), edited.EditedMarker!.FontSize);
        Assert.Equal(edited.EditedMarker.Bounds.Size, edited.EditedTarget!.Bounds.Size);
        Assert.True(edited.EditedTarget.Bounds.Height < ThemeVisuals.PhoneMinTarget);
        // Nothing spills, so the edited row's list item keeps its clip and its place in the drawing order.
        var item = Rows(window)[2].FindAncestorOfType<ListBoxItem>()!;
        Assert.False(item.IsSet(Visual.ZIndexProperty));
        Assert.False(item.IsSet(Visual.ClipToBoundsProperty));
        Assert.False(edited.IsSet(Visual.ClipToBoundsProperty));

        // The versions sheet's close button and the mention rows keep the theme's size.
        var sheet = view.ShowVersions(Rows(window)[2].Line!);
        Dispatcher.UIThread.RunJobs();
        Assert.False(sheet.CloseButton.IsSet(Layoutable.MinHeightProperty));
        Assert.False(sheet.CloseButton.IsSet(Layoutable.MinWidthProperty));
        sheet.Close();
        Assert.All(MentionRows(window, view), r => Assert.Equal(0, r.MinHeight));
        window.Close();
    }

    [AvaloniaFact]
    public void In_phone_ui_the_avatar_answers_touches_over_48_dp_without_moving()
    {
        using var theme = new BundledTheme("void");
        var (window, host, view) = Show();
        var row = Rows(window)[0];
        // Measured from the group stroke, the top of the message (the date separator above it takes the phone caption size).
        Point avatarAt = row.Avatar.TranslatePoint(default, row.StrokeBorder)!.Value;
        Point bodyAt = row.Body.TranslatePoint(default, row.StrokeBorder)!.Value;

        ThemeVisuals.SetIsPhone(host, true);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        // The avatar keeps its drawn size and place, and the text beside it does not move.
        Assert.Equal(new Size(ChatAvatar.AvatarSize, ChatAvatar.AvatarSize), row.Avatar.Bounds.Size);
        Assert.Equal(avatarAt, row.Avatar.TranslatePoint(default, row.StrokeBorder));
        Assert.Equal(bodyAt.X, row.Body.TranslatePoint(default, row.StrokeBorder)!.Value.X);
        // Its target is 48 dp square, centred on it.
        AssertTarget(row.AvatarTarget, row.Avatar, window);

        // A touch on the clear edge of the target, off the drawn avatar, opens the profile.
        AuthorSelectedEventArgs? opened = null;
        view.AuthorSelected += (_, e) => opened = e;
        Point corner = row.Avatar.TranslatePoint(new Point(ChatAvatar.AvatarSize + 4, ChatAvatar.AvatarSize + 4), window)!.Value;
        Tap(window, corner);
        Assert.Equal(_charles, opened?.Line.AuthorId);
        Assert.Same(row.Avatar, opened?.Anchor);
        window.Close();
    }

    [AvaloniaFact]
    public void In_phone_ui_the_edited_caption_answers_touches_over_48_dp()
    {
        using var theme = new BundledTheme("paper");
        var (window, host, view) = Show();
        ThemeVisuals.SetIsPhone(host, true);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var body = Rows(window)[2].Body;

        Assert.Equal(Number("font.size.phone.small"), body.EditedMarker!.FontSize);
        AssertTarget(body.EditedTarget!, body.EditedMarker, window);

        // A touch just over the caption, on the target's clear edge outside the message text, still asks for the versions.
        MessageVersionsRequestedEventArgs? asked = null;
        view.VersionsRequested += (_, e) => asked = e;
        var marker = body.EditedMarker;
        Point over = marker.TranslatePoint(new Point(marker.Bounds.Width / 2, -6), window)!.Value;
        Assert.True(body.TranslatePoint(default, window)!.Value.Y > over.Y);
        Tap(window, over);
        Assert.Equal(3L, asked?.Line.N);
        Assert.Same(marker, asked?.Anchor);

        // And just under it, where the edge lies over the next message: the edited row is drawn over its neighbours, so the edge wins.
        asked = null;
        var next = Rows(window)[3];
        Point under = marker.TranslatePoint(new Point(marker.Bounds.Width / 2, marker.Bounds.Height + 8), window)!.Value;
        Assert.True(next.TranslatePoint(default, window)!.Value.Y < under.Y);
        Tap(window, under);
        Assert.Equal(3L, asked?.Line.N);

        // Back on the desktop the row is an ordinary list item again.
        ThemeVisuals.SetIsPhone(host, false);
        Dispatcher.UIThread.RunJobs();
        var item = Rows(window)[2].FindAncestorOfType<ListBoxItem>()!;
        Assert.False(item.IsSet(Visual.ZIndexProperty));
        Assert.False(item.IsSet(Visual.ClipToBoundsProperty));
        Assert.False(body.IsSet(Visual.ClipToBoundsProperty));
        window.Close();
    }

    [AvaloniaFact]
    public void In_phone_ui_a_touch_on_an_edited_caption_opens_that_message_even_where_a_neighbour_spills_over_it()
    {
        using var theme = new BundledTheme("void");
        var (window, host, view) = Show(adjacentEdits: true);
        ThemeVisuals.SetIsPhone(host, true);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var first = Rows(window)[2].Body.EditedMarker!;
        var second = Rows(window)[3].Body.EditedMarker!;
        MessageVersionsRequestedEventArgs? asked = null;
        view.VersionsRequested += (_, e) => asked = e;

        // The two captions' 48 dp areas overlap; a touch on either drawn caption opens its own message.
        Point onFirst = first.TranslatePoint(new Point(first.Bounds.Width / 2, first.Bounds.Height - 1), window)!.Value;
        Point onSecond = second.TranslatePoint(new Point(second.Bounds.Width / 2, 1), window)!.Value;
        Assert.True(Rows(window)[3].Body.EditedTarget!.TranslatePoint(default, window)!.Value.Y < onFirst.Y);
        Tap(window, onFirst);
        Assert.Equal(3L, asked?.Line.N);
        Tap(window, onSecond);
        Assert.Equal(4L, asked?.Line.N);

        // On the clear spill, the nearer caption takes the touch.
        Point overFirst = first.TranslatePoint(new Point(first.Bounds.Width / 2, -6), window)!.Value;
        Tap(window, overFirst);
        Assert.Equal(3L, asked?.Line.N);
        Point underSecond = second.TranslatePoint(new Point(second.Bounds.Width / 2, second.Bounds.Height + 6), window)!.Value;
        Tap(window, underSecond);
        Assert.Equal(4L, asked?.Line.N);

        // Just under the first caption, where both areas overlap but the first caption is nearer, the first takes it.
        Point underFirst = first.TranslatePoint(new Point(first.Bounds.Width / 2, first.Bounds.Height + 1), window)!.Value;
        var secondTarget = Rows(window)[3].Body.EditedTarget!;
        Assert.True(secondTarget.TranslatePoint(default, window)!.Value.Y < underFirst.Y);
        Assert.True(Rows(window)[3].TranslatePoint(default, window)!.Value.Y > underFirst.Y);
        Tap(window, underFirst);
        Assert.Equal(3L, asked?.Line.N);
        window.Close();
    }

    [AvaloniaFact]
    public void In_phone_ui_a_neighbours_button_under_the_caption_spill_takes_the_touch()
    {
        using var theme = new BundledTheme("void");
        var (window, host, view) = Show(attachmentBelow: true);
        ThemeVisuals.SetIsPhone(host, true);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var target = Rows(window)[2].Body.EditedTarget!;
        var open = Rows(window)[3].GetVisualDescendants().OfType<Button>().Single();
        MessageVersionsRequestedEventArgs? asked = null;
        view.VersionsRequested += (_, e) => asked = e;
        int opened = 0;
        open.Click += (_, _) => opened++;

        // The attachment's button, at the top of the next message, lies under the caption's spill: the button takes the touch.
        Point targetTop = target.TranslatePoint(default, window)!.Value;
        Point buttonTop = open.TranslatePoint(default, window)!.Value;
        var onButton = new Point(Math.Max(targetTop.X, buttonTop.X) + 2, buttonTop.Y + 2);
        Assert.InRange(onButton.Y, targetTop.Y, targetTop.Y + target.Bounds.Height);
        Assert.InRange(onButton.X, targetTop.X, targetTop.X + target.Bounds.Width);
        Assert.InRange(onButton.X, buttonTop.X, buttonTop.X + open.Bounds.Width);
        Tap(window, onButton);
        Assert.Equal(1, opened);
        Assert.Null(asked);
        window.Close();
    }

    [AvaloniaFact]
    public void In_phone_ui_the_versions_sheet_close_button_is_48_dp_and_back_on_the_desktop_it_is_not()
    {
        using var theme = new BundledTheme("void");
        var (window, host, view) = Show();
        ThemeVisuals.SetIsPhone(host, true);
        Dispatcher.UIThread.RunJobs();

        var sheet = view.ShowVersions(Rows(window)[2].Line!);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.True(sheet.CloseButton.Bounds.Width >= ThemeVisuals.PhoneMinTarget, $"{sheet.CloseButton.Bounds.Width} wide");
        Assert.True(sheet.CloseButton.Bounds.Height >= ThemeVisuals.PhoneMinTarget, $"{sheet.CloseButton.Bounds.Height} tall");

        ThemeVisuals.SetIsPhone(host, false);
        Dispatcher.UIThread.RunJobs();
        Assert.False(sheet.CloseButton.IsSet(Layoutable.MinHeightProperty));
        Assert.False(sheet.CloseButton.IsSet(Layoutable.MinWidthProperty));
        window.Close();
    }

    [AvaloniaFact]
    public void In_phone_ui_the_mention_rows_are_48_dp_tall()
    {
        using var theme = new BundledTheme("paper");
        var (window, host, view) = Show();
        ThemeVisuals.SetIsPhone(host, true);
        Dispatcher.UIThread.RunJobs();

        var rows = MentionRows(window, view);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.True(r.Bounds.Height >= ThemeVisuals.PhoneMinTarget, $"{r.Bounds.Height} tall"));
        window.Close();
    }

    // The target is at least 48 dp square and centred on what it holds, which keeps its own size.
    private static void AssertTarget(ChatTouchTarget target, Control content, Window window)
    {
        Assert.True(target.Bounds.Width >= ThemeVisuals.PhoneMinTarget, $"{target.Bounds.Width} wide");
        Assert.True(target.Bounds.Height >= ThemeVisuals.PhoneMinTarget, $"{target.Bounds.Height} tall");
        Point targetCentre = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        Point contentCentre = content.TranslatePoint(new Point(content.Bounds.Width / 2, content.Bounds.Height / 2), window)!.Value;
        Assert.Equal(targetCentre.X, contentCentre.X, 1);
        Assert.Equal(targetCentre.Y, contentCentre.Y, 1);
    }

    // A touch where the person sees the screen: the frame is drawn first, since touches are tested against what was drawn.
    private static void Tap(Window window, Point at)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    // Typing an @ offers the two members; the rows as drawn.
    private static List<Border> MentionRows(Window window, ChatView view)
    {
        ((ChatViewModel)view.DataContext!).Draft = "@";
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return [.. window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("mention-row") && b.IsEffectivelyVisible)];
    }

    private static TextBlock Header(ChatMessageRow row, string text) =>
        row.GetVisualDescendants().OfType<TextBlock>().First(t => t is not ChatMessageText && t.Text == text);

    // Charles, Dom's reply, then Charles again with an edited message and one more line. With adjacentEdits those two are short edited
    // lines, one under the other, and Dom answers below them. With attachmentBelow the edited message is short and the line under it is
    // a file alone, drawn as an "Open" button, and Dom answers below it.
    private static (Window Window, Border Host, ChatView View) Show(bool adjacentEdits = false, bool attachmentBelow = false)
    {
        var transport = new FakeWireTransport();
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "Dom", TimeZoneInfo.Utc);
        var client = new WireClient(transport, transport.Codec, new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "phone-test", DeviceClass = "android", ClientBuild = "test" }, new FakeClock());
        var roster = new ChatRosterDictionary();
        roster.Replace([new GcMemberItem(_charles, "Charles", "agent", "member"), new GcMemberItem(_dom, "Dom", "human", "member")]);
        var vm = new ChatViewModel(new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "Dom"), timeline, roster));
        vm.Lines.Add(new ChatLine(1, _charles, "Charles", "09:12", "The staging deploy is ready.", false, false) { Role = "agent", At = _now.AddMinutes(-60) });
        vm.Lines.Add(new ChatLine(2, _dom, "Dom", "09:20", "Thanks, I will look after the stand-up.", false, true) { At = _now.AddMinutes(-50) });
        vm.Lines.Add(new ChatLine(3, _charles, "Charles", "09:24", adjacentEdits || attachmentBelow ? "Ok." : "Approved. It goes out at ten.", true, false) { Role = "agent", At = _now.AddMinutes(-46) });
        string next = adjacentEdits ? "Ok." : attachmentBelow ? string.Empty : "I will post when it is out.";
        vm.Lines.Add(new ChatLine(4, _charles, "Charles", "09:25", next, adjacentEdits, false)
        {
            Role = "agent",
            At = _now.AddMinutes(-45),
            Attachments = attachmentBelow ? [new ChatAttachment("file", "release-notes")] : [],
        });
        if (adjacentEdits || attachmentBelow) vm.Lines.Add(new ChatLine(5, _dom, "Dom", "09:26", "Thanks.", false, true) { At = _now.AddMinutes(-44) });
        var view = new ChatView { Clock = new FakeClock(_now), DataContext = vm, AttachmentPresenter = attachmentBelow ? new OpenButtons() : null };
        var host = new Border { Child = view };
        var window = new Window { Content = host, Width = 412, Height = 915 };
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return (window, host, view);
    }

    // Draws a message's attachments as one "Open" button, as the attachments module draws a file's open action.
    private sealed class OpenButtons : IChatAttachmentPresenter
    {
        public Control? CreateStrip(ChatLine line) => new Button { Content = "Open" };

        public Control? CreateAttachButton(IChatAttachmentDraft draft) => null;

        public Control? CreatePendingTray(IChatAttachmentDraft draft) => null;
    }

    private static List<ChatMessageRow> Rows(Window window) =>
        [.. window.GetVisualDescendants().OfType<ChatMessageRow>().Where(r => r.Line is not null).OrderBy(r => r.Line!.N)];
}
