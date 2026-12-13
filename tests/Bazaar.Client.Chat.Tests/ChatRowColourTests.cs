using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Theme;
using Cdax.Testing;

namespace Bazaar.Client.Chat.Tests;

/// <summary>The role badge and the presence dot take their colours from theme tokens per role kind and per presence label (docs/design/93, 41).</summary>
public class ChatRowColourTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");

    [Fact]
    public void Role_kind_and_presence_hue_follow_the_wire_values()
    {
        Assert.Equal("owner", Line("owner", null).RoleKind);
        Assert.Equal("human", Line("Human", null).RoleKind);
        Assert.Equal("agent", Line("engineer", null).RoleKind);
        Assert.Equal("agent", Line(null, null).RoleKind);

        string[] labels = ["working", "reviewing", "thinking", "in meeting", "researching", "sleeping", "on vacation", "helping another project"];
        var hues = labels.Select(l => Line(null, l).PresenceHue).ToArray();
        Assert.All(hues, h => Assert.InRange(h, 0, ChatLine.HueCount - 1));
        Assert.Equal(labels.Length, hues.Distinct().Count());
        Assert.Equal(-1, Line(null, "something else").PresenceHue);
        Assert.Equal(-1, Line(null, null).PresenceHue);
    }

    [AvaloniaFact]
    public void Badges_stay_neutral_and_each_presence_label_draws_its_own_theme_colour()
    {
        ApplyVoidTheme();
        var window = ShowRows(out _);

        // Colour belongs to people (doc 101 section 1.1): every role badge is the same unfilled outline, whatever the role.
        var badges = window.GetVisualDescendants().OfType<ChatRoleBadge>().Where(b => b.IsEffectivelyVisible).ToDictionary(b => b.Text!);
        foreach (var role in new[] { "owner", "human", "engineer" })
        {
            Assert.Null(badges[role].Pill.Background);
            Assert.Equal(Brush("color.border.default"), Fill(badges[role].Pill.BorderBrush));
        }

        var dots = window.GetVisualDescendants().OfType<ChatPresenceDot>().Where(d => d.IsEffectivelyVisible).ToDictionary(d => d.Label!);
        Assert.Equal(Brush("color.hue.1"), Fill(dots["working"].Fill));
        Assert.Equal(Brush("color.hue.2"), Fill(dots["thinking"].Fill));
        Assert.Equal(Brush("color.accent.default"), Fill(dots["unlisted"].Fill));
        Assert.NotEqual(Fill(dots["working"].Fill), Fill(dots["thinking"].Fill));
        Assert.Equal("Presence: working", global::Avalonia.Automation.AutomationProperties.GetName(dots["working"]));
    }

    [AvaloniaFact]
    public void Row_render_can_be_saved_as_a_screenshot()
    {
        ApplyVoidTheme();
        var window = ShowRows(out _);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        string? dir = Environment.GetEnvironmentVariable("BAZAAR_SCREENSHOT_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        using var file = File.Create(Path.Combine(dir, "chat-row-role-presence-colours.png"));
        frame.Save(file, new global::Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static ChatLine Line(string? role, string? presence) =>
        new(1, Guid.NewGuid(), "Ada", "09:00", "x", false, false) { Role = role, Presence = presence };

    private static Window ShowRows(out ChatViewModel vm)
    {
        var transport = new FakeWireTransport();
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "me", TimeZoneInfo.Utc);
        var client = new WireClient(transport, transport.Codec, new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "linux-test", DeviceClass = "linux", ClientBuild = "test" }, new FakeClock());
        vm = new ChatViewModel(new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "me"), timeline));
        vm.Lines.Add(new ChatLine(1, Guid.NewGuid(), "Dom-tron", "09:10", "Ship the C-16 slice.", false, false) { Role = "owner" });
        vm.Lines.Add(new ChatLine(2, Guid.NewGuid(), "Charles [agent]", "09:12", "On it.", false, false) { Role = "engineer", Model = "Sonnet 5.5", Cost = "$0.0042", Presence = "working" });
        vm.Lines.Add(new ChatLine(3, Guid.NewGuid(), "Mira [agent]", "09:13", "Thinking about the colours.", true, false) { Role = "designer", Model = "Haiku 5.5", Cost = "$0.0011", Presence = "thinking" });
        vm.Lines.Add(new ChatLine(4, Guid.NewGuid(), "Sam", "09:14", "Looks fine to me.", false, false) { Role = "human" });
        vm.Lines.Add(new ChatLine(5, Guid.NewGuid(), "Odd [agent]", "09:15", "Unlisted label.", false, false) { Role = "reviewer", Presence = "unlisted" });
        var window = new Window { Content = ChatViewFactory.Instance.Create(vm), Width = 640, Height = 420 };
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void ApplyVoidTheme()
    {
        var theme = BundledThemes.Load("void");
        var dictionary = new ResourceDictionary();
        foreach (var spec in ThemeTokens.Required.Where(s => s.Kind == TokenKind.Colour))
        {
            var hex = theme.Tokens[spec.Name];
            // Theme colours are #RRGGBB or #RRGGBBAA; Avalonia reads #AARRGGBB.
            dictionary["Bazaar.brush." + spec.Name] = new SolidColorBrush(Color.Parse(hex.Length == 9 ? "#" + hex[7..] + hex[1..7] : hex));
        }

        Application.Current!.Resources.MergedDictionaries.Clear();
        Application.Current.Resources.MergedDictionaries.Add(dictionary);
    }

    private static Color Brush(string token)
    {
        Assert.True(Application.Current!.TryGetResource("Bazaar.brush." + token, null, out object? brush), token);
        return ((SolidColorBrush)brush!).Color;
    }

    private static Color Fill(IBrush? brush) => ((ISolidColorBrush)brush!).Color;
}
