using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Bazaar.Client.Mail.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;

namespace Bazaar.Client.Mail.Tests;

/// <summary>The mail panes take every colour from the theme (doc 101 sections 1.1 and 6), follow a live theme switch, and render in the bundled themes.</summary>
public class MailThemeTests
{
    private static Control View(string kind, string model)
    {
        var registry = PaneRegistry.Compose(MailPanes.Modules);
        return registry.CreateView(registry.Create(MailTestSupport.Descriptor(kind, model)));
    }

    private static IBrush Token(string token) => (IBrush)Application.Current!.FindResource("Bazaar.brush." + token)!;

    [AvaloniaFact]
    public void A_message_card_is_a_raised_surface_and_follows_a_theme_switch()
    {
        ThemedFrames.Apply("void");
        var view = View(MailPaneKinds.Mailbox, MailTestSupport.MailboxModel);
        var window = new Window { Content = view, Width = 900, Height = 700 };
        window.Show();
        var card = view.GetLogicalDescendants().OfType<Border>().First(b => AutomationProperties.GetName(b) == "Hello from alice@example.org");

        Assert.Same(Token("color.surface.raised"), card.Background);
        Assert.Same(Token("color.border.default"), card.BorderBrush);

        ThemedFrames.Apply("paper");
        Assert.Same(Token("color.surface.raised"), card.Background);
        Assert.Equal(Application.Current!.FindResource("Bazaar.radius.md"), card.CornerRadius.TopLeft);
        window.Close();
    }

    [AvaloniaFact]
    public void Sender_and_time_sit_apart_instead_of_in_one_joined_line()
    {
        ThemedFrames.Apply("void");
        var texts = View(MailPaneKinds.Mailbox, MailTestSupport.MailboxModel).GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

        Assert.Contains("alice@example.org", texts);
        Assert.DoesNotContain(texts, t => t is not null && t.Contains("alice@example.org - ", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void A_dns_status_is_a_pill_in_its_health_colour()
    {
        ThemedFrames.Apply("void");
        var view = View(MailPaneKinds.Dns, MailTestSupport.DnsModel);
        var window = new Window { Content = view, Width = 900, Height = 700 };
        window.Show();

        Border Pill(string word) => view.GetLogicalDescendants().OfType<Border>().Single(b => b.Child is TextBlock { Text: var text } && text == word);
        Assert.Same(Token("color.health.healthy.background"), Pill("Pass").Background);
        Assert.Same(Token("color.health.degraded.background"), Pill("Warn").Background);
        Assert.Same(Token("color.health.failing.background"), Pill("Fail").Background);
        Assert.Same(Token("color.health.unobserved.background"), Pill("Not applicable").Background);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void Mail_panes_render_in_the_bundled_themes(string theme)
    {
        ThemedFrames.Apply(theme);
        ThemedFrames.Save(ThemedFrames.Pane("Mail", View(MailPaneKinds.Mailbox, MailTestSupport.MailboxModel)), $"mail-mailbox-{theme}", 900, 700);
        ThemedFrames.Save(ThemedFrames.Pane("Mail domain", View(MailPaneKinds.Dns, MailTestSupport.DnsModel)), $"mail-dns-{theme}", 900, 700);
    }
}
