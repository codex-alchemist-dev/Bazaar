using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Motion.Avalonia;
using Cdax.Testing;

namespace Bazaar.Client.Chat.Tests;

/// <summary>
/// The chat view's phone profile (doc 101 section 6.1; doc 93 "Desktop and phone split"): the same view, placed in phone UI
/// (<see cref="ThemeVisuals.IsPhoneProperty"/>, which the phone shell sets), reads the phone type tokens, keeps its controls at 48 dp,
/// shows no hover fill and no key hints. Outside phone UI it is the desktop chat, unchanged.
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

    private static TextBlock Header(ChatMessageRow row, string text) =>
        row.GetVisualDescendants().OfType<TextBlock>().First(t => t is not ChatMessageText && t.Text == text);

    private static (Window Window, Border Host, ChatView View) Show()
    {
        var transport = new FakeWireTransport();
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "Dom", TimeZoneInfo.Utc);
        var client = new WireClient(transport, transport.Codec, new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "phone-test", DeviceClass = "android", ClientBuild = "test" }, new FakeClock());
        var vm = new ChatViewModel(new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "Dom"), timeline));
        vm.Lines.Add(new ChatLine(1, _charles, "Charles", "09:12", "The staging deploy is ready.", false, false) { Role = "agent", At = _now.AddMinutes(-60) });
        vm.Lines.Add(new ChatLine(2, _dom, "Dom", "09:20", "Thanks, I will look after the stand-up.", false, true) { At = _now.AddMinutes(-50) });
        var view = new ChatView { Clock = new FakeClock(_now), DataContext = vm };
        var host = new Border { Child = view };
        var window = new Window { Content = host, Width = 412, Height = 915 };
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return (window, host, view);
    }

    private static List<ChatMessageRow> Rows(Window window) =>
        [.. window.GetVisualDescendants().OfType<ChatMessageRow>().Where(r => r.Line is not null).OrderBy(r => r.Line!.N)];
}
