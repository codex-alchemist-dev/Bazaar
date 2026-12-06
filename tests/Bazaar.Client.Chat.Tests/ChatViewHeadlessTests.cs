using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Abstractions;

using Bazaar.Contracts.Wire;
using Cdax.Testing;

namespace Bazaar.Client.Chat.Tests;

public class ChatViewHeadlessTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");

    [AvaloniaFact]
    public void Main_window_shows_the_chat_lines_and_the_draft_box()
    {
        var transport = new FakeWireTransport();
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember> { [Guid.Empty] = new("Charles", IsAgent: true) }, "me", TimeZoneInfo.Utc);
        timeline.Apply(new WireGcMessage(_gc, 1, 1, Guid.NewGuid(), Guid.Empty, "first line", DateTimeOffset.UnixEpoch, false, [], null));
        var client = new WireClient(transport, transport.Codec, new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "linux-test", DeviceClass = "linux", ClientBuild = "test" }, new FakeClock());
        var session = new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "me"), timeline);
        var vm = new ChatViewModel(session);

        var window = new Window { Content = ChatViewFactory.Instance.Create(vm) };
        window.Show();

        var lines = window.GetVisualDescendants().OfType<ListBox>().Single();
        Assert.Equal(1, lines.ItemCount);
        Assert.NotNull(window.GetVisualDescendants().OfType<TextBox>().SingleOrDefault());
    }

    [AvaloniaFact]
    public async Task A_long_chat_scrolls_to_show_the_newest_message()
    {
        var (window, _, vm) = Show();
        window.Width = 400;
        window.Height = 300;
        for (int n = 1; n <= 60; n++)
            vm.Lines.Add(new ChatLine(n, Guid.Empty, "Ada", "09:00", "line " + n, false, false));

        for (int tries = 0; tries < 20; tries++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        var list = window.GetVisualDescendants().OfType<ListBox>().Single();
        var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 1, $"Offset {scroll.Offset.Y}, viewport {scroll.Viewport.Height}, extent {scroll.Extent.Height}.");
    }

    private static (Window Window, ChatView View, ChatViewModel Vm) Show()
    {
        var transport = new FakeWireTransport();
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "me", TimeZoneInfo.Utc);
        var client = new WireClient(transport, transport.Codec, new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "linux-test", DeviceClass = "linux", ClientBuild = "test" }, new FakeClock());
        var session = new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "me"), timeline);
        var vm = new ChatViewModel(session);
        var view = new ChatView { DataContext = vm };
        var window = new Window { Content = view };
        window.Show();
        return (window, view, vm);
    }

    private static bool IsShown(Window window, string text) =>
        window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text && t.IsEffectivelyVisible);

    [AvaloniaFact]
    public void Row_shows_badges_chip_and_edited_marker_only_when_the_data_is_set()
    {
        var (window, _, vm) = Show();
        var author = Guid.NewGuid();
        vm.Lines.Add(new ChatLine(1, author, "Dom-tron [agent]", "09:14", "full", Edited: true, Own: false)
        {
            Role = "owner",
            Model = "Sonnet 5.5",
            Cost = "$0.02",
            Presence = "working",
        });
        vm.Lines.Add(new ChatLine(2, Guid.NewGuid(), "Plain", "09:15", "bare", Edited: false, Own: false));
        window.UpdateLayout();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.True(IsShown(window, "owner"));
        Assert.True(IsShown(window, "Sonnet 5.5"));
        Assert.True(IsShown(window, "$0.02"));
        Assert.True(IsShown(window, "09:14"));
        Assert.True(IsShown(window, "DT"));
        Assert.Equal(1, window.GetVisualDescendants().OfType<TextBlock>().Count(t => t.Text == "(edited)" && t.IsEffectivelyVisible));
        // Two rows exist, but the second sets none of the optional data, so nothing else shows.
        Assert.Equal(1, window.GetVisualDescendants().OfType<TextBlock>().Count(t => t.Text == "owner" && t.IsEffectivelyVisible));
        Assert.Equal(1, window.GetVisualDescendants().OfType<global::Avalonia.Controls.Shapes.Ellipse>().Count(e => e.IsEffectivelyVisible && Equals(ToolTip.GetTip(e), "working")));
    }

    [AvaloniaFact]
    public void A_narrow_row_wraps_its_badges_instead_of_clipping_them()
    {
        var (window, _, vm) = Show();
        window.Width = 300;
        vm.Lines.Add(new ChatLine(1, Guid.NewGuid(), "Charles [agent]", "04:23", "hi", Edited: false, Own: false)
        {
            Role = "engineer",
            Model = "Sonnet 5.5",
            Cost = "$0.0042",
        });
        window.UpdateLayout();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var list = window.GetVisualDescendants().OfType<ListBox>().Single();
        var limit = list.Bounds.Width;
        foreach (var text in new[] { "engineer", "Sonnet 5.5", "$0.0042" })
        {
            var block = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == text && t.IsEffectivelyVisible);
            var right = global::Avalonia.VisualExtensions.TranslatePoint(block, new global::Avalonia.Point(block.Bounds.Width, 0), list)!.Value.X;
            Assert.True(right <= limit, $"'{text}' ends at {right}px in a {limit}px list");
        }
    }

    [Fact]
    public void Line_computes_flags_initials_and_a_stable_hue()
    {
        var id = Guid.NewGuid();
        var bare = new ChatLine(1, id, "Ada Lovelace", "10:00", "x", false, false);
        Assert.False(bare.HasRole || bare.HasModel || bare.HasCost || bare.HasPresence);
        Assert.Equal("AL", bare.Initials);
        Assert.Equal("DT", new ChatLine(2, id, "Dom-tron [agent]", "10:00", "x", false, false).Initials);
        Assert.Equal(bare.AvatarHue, new ChatLine(3, id, "Other", "10:01", "y", false, false).AvatarHue);
        Assert.InRange(bare.AvatarHue, 0, ChatLine.HueCount - 1);
    }

    [AvaloniaFact]
    public void Rail_is_hidden_without_a_model_and_selection_follows_the_list()
    {
        var (window, view, _) = Show();
        Assert.False(window.GetVisualDescendants().OfType<GcRailView>().Single().IsVisible);

        var rail = new GcRailViewModel();
        var a = new GcRailItem(Guid.NewGuid(), "General", 3);
        var b = new GcRailItem(Guid.NewGuid(), "Build Room");
        rail.Items.Add(a);
        rail.Items.Add(b);
        int raised = 0;
        rail.SelectedChanged += (_, _) => raised++;
        view.Rail = rail;
        window.UpdateLayout();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.True(window.GetVisualDescendants().OfType<GcRailView>().Single().IsVisible);
        var list = window.GetVisualDescendants().OfType<GcRailView>().Single().GetVisualDescendants().OfType<ListBox>().Single();
        Assert.Equal(2, list.ItemCount);
        Assert.True(IsShown(window, "3"));

        list.SelectedItem = b;
        Assert.Same(b, rail.Selected);
        rail.Select(a.Id);
        Assert.Same(a, list.SelectedItem);
        Assert.Equal(2, raised);

        view.Rail = null;
        Assert.False(window.GetVisualDescendants().OfType<GcRailView>().Single().IsVisible);
    }
}
