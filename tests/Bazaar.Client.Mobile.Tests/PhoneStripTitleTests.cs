using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Mobile.Tests;

/// <summary>
/// The phone's chat-name strip names pages by the chat's title and the panes' names, never by ids or pane kinds (doc 100 section 5).
/// The frames render the folded phone shell at 412x915 with the real Void and Paper themes.
/// </summary>
public class PhoneStripTitleTests
{
    // The first panes of the Android distribution, with the chat moved to the cover page as doc 100 section 5 asks.
    private static readonly string[] _kinds = ["bazaar.gc", "bazaar.kanban", "bazaar.dashboard", "bazaar.approvals", "bazaar.vault-search"];

    private static PaneRegistry Registry(params string[] kinds)
    {
        var registry = new PaneRegistry();
        foreach (var kind in kinds)
        {
            registry.Register(kind, descriptor => new GenericPaneViewModel(descriptor));
        }

        return registry;
    }

    private static string[] ButtonTexts(PhoneShell shell) =>
        [.. shell.Strip.NameButtons.Select(button => ((TextBlock)button.Content!).Text ?? string.Empty)];

    [AvaloniaFact]
    public void The_strip_shows_the_chat_title_and_pane_names_never_kinds()
    {
        var shell = new PhoneShell(Registry(_kinds));
        var window = new Window { Content = shell, Width = 412, Height = 915 };
        window.Show();

        Assert.Equal(["Chats", "Board", "Dashboard", "Approvals", "Vault"], shell.Strip.State.Names.ToArray());

        shell.ChatTitle = "Launch room";

        Assert.Equal(["Launch room", "Board", "Dashboard", "Approvals", "Vault"], shell.Strip.State.Names.ToArray());
        Assert.Equal(["Launch room", "Board", "Dashboard", "Approvals", "Vault"], ButtonTexts(shell));
        Assert.Equal("Launch room", shell.Strip.State.Current);
        Assert.DoesNotContain(ButtonTexts(shell), text => text.Contains("bazaar.", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public void A_title_change_keeps_the_page_and_a_cleared_title_reads_chats()
    {
        var shell = new PhoneShell(Registry(_kinds));
        shell.GoToPage(2);

        shell.ChatTitle = "  Design review ";
        Assert.Equal("Design review", shell.Strip.State.Names[0]);
        Assert.Equal(2, shell.Strip.State.Selected);

        shell.ChatTitle = null;
        Assert.Equal("Chats", shell.Strip.State.Names[0]);
    }

    [AvaloniaFact]
    public void Unfolded_pages_name_both_panes()
    {
        var shell = new PhoneShell(Registry(_kinds)) { ChatTitle = "Launch room" };
        shell.ApplyPosture(Postures.Flat, HalfOpenLayoutPolicy.UnfoldedIfWide, 900);

        Assert.Equal(["Launch room, Board", "Dashboard, Approvals", "Vault"], shell.Strip.State.Names.ToArray());
    }

    [AvaloniaFact]
    public void A_folded_page_gives_its_pane_the_full_width_and_an_unfolded_page_splits_it()
    {
        // The pager needs the Fluent control templates to show its pages, as on a device.
        ThemedFrames.Apply("void");
        var shell = new PhoneShell(Registry(_kinds), Body);
        var window = new Window { Content = shell, Width = 412, Height = 915 };
        window.Show();
        shell.ApplyPosture(Postures.Flat, HalfOpenLayoutPolicy.UnfoldedIfWide, 412);
        Settle(window);

        var folded = PaneCards(window);
        Assert.NotEmpty(folded);
        Assert.True(folded[0].Bounds.Width > 412 * 0.8, $"A folded pane is {folded[0].Bounds.Width} wide in a 412 window.");

        window.Width = 900;
        shell.ApplyPosture(Postures.Flat, HalfOpenLayoutPolicy.UnfoldedIfWide, 900);
        Settle(window);
        var unfolded = PaneCards(window);
        Assert.Equal(2, unfolded.Count);
        Assert.InRange(unfolded[0].Bounds.Width, 900 * 0.4, 900 * 0.5);
        Assert.Equal(unfolded[0].Bounds.Width, unfolded[1].Bounds.Width, 1);
        window.Close();
    }

    private static void Settle(Window window)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        window.UpdateLayout();
    }

    // The raised card each pane body sits in on the page on screen.
    private static List<Border> PaneCards(Window window) =>
        [.. window.GetVisualDescendants().OfType<Border>().Where(border => border.Child is TextBlock { Text: var text } && text!.EndsWith("here.", StringComparison.Ordinal) && border.IsEffectivelyVisible && border.Bounds.Width > 0)];

    [AvaloniaFact]
    public void Page_names_from_the_head_still_win()
    {
        var shell = new PhoneShell(Registry(_kinds), pageTitle: kinds => kinds[0].ToUpperInvariant()) { ChatTitle = "Launch room" };

        Assert.Equal("BAZAAR.GC", shell.Strip.State.Names[0]);
    }

    [Theory]
    [InlineData("bazaar.gc", null, "Chats")]
    [InlineData("bazaar.gc", " ", "Chats")]
    [InlineData("bazaar.gc", "Launch room", "Launch room")]
    [InlineData("bazaar.kanban", "Launch room", "Board")]
    [InlineData("bazaar.vault-search", null, "Vault")]
    [InlineData("bazaar.approvals", null, "Approvals")]
    [InlineData("bazaar.agent-analytics", null, "Agent analytics")]
    [InlineData("bazaar.support.report", null, "Report a problem")]
    [InlineData("plain", null, "Plain")]
    public void A_pane_is_named_by_its_title(string kind, string? chatTitle, string expected) =>
        Assert.Equal(expected, PhonePageTitles.Title(kind, chatTitle));

    [Fact]
    public void The_chat_title_comes_from_the_gc_list()
    {
        var launch = Guid.NewGuid();
        var other = Guid.NewGuid();
        var reply = new GcListReply(
            [
                new GcListItem(other, "General", "general", 4, 10, null),
                new GcListItem(launch, " Launch room ", "general", 3, 2, null),
            ],
            HasMore: false,
            DefaultGcId: other);

        Assert.Equal("Launch room", PhonePageTitles.ChatTitleFrom(reply, launch));
        Assert.Null(PhonePageTitles.ChatTitleFrom(reply, Guid.NewGuid()));
        Assert.Null(PhonePageTitles.ChatTitleFrom(new GcListReply([new GcListItem(launch, "", "general", 1, 0, null)], false, null), launch));
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void The_phone_shell_renders_chat_titles_in_the_bundled_themes(string theme)
    {
        ThemedFrames.Apply(theme);
        var shell = new PhoneShell(Registry(_kinds), Body) { ChatTitle = "Launch room" };

        ThemedFrames.Save(shell, $"phone-strip-titles-{theme}", 412, 915, () =>
        {
            Assert.Equal("Launch room", shell.Strip.State.Current);
            Assert.Equal(["Launch room", "Board", "Dashboard", "Approvals", "Vault"], ButtonTexts(shell));
        });
    }

    // A stand-in body per pane, as a head passes its real views, so the frame shows the strip over content rather than raw kinds.
    private static TextBlock Body(string kind)
    {
        var text = new TextBlock
        {
            Text = kind == PhonePageTitles.ChatPaneKind ? "Messages in Launch room appear here." : $"{PhonePageTitles.Title(kind, null)} opens here.",
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
        };
        text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("Bazaar.brush.color.text.secondary"));
        return text;
    }
}
