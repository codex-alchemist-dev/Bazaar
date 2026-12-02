using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Mail.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;

namespace Bazaar.Client.Mail.Tests;

public class MailPaneHeadlessTests
{
    private static Control View(string kind, string model, out List<string> texts)
    {
        var registry = PaneRegistry.Compose(MailPanes.Modules);
        var view = registry.CreateView(registry.Create(MailTestSupport.Descriptor(kind, model)));
        var window = new Window { Content = view, Width = 900, Height = 700 };
        window.Show();
        texts = [.. view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty)];
        return view;
    }

    [AvaloniaFact]
    public void Quarantine_view_shows_digest_and_metadata_with_no_buttons()
    {
        var view = View(MailPaneKinds.Quarantine, MailTestSupport.QuarantineModel, out var texts);

        Assert.Contains("Digest 2026-11-30: 3 held, 1 released, 2 purged, 0 reported", texts);
        Assert.Contains(texts, t => t.Contains("bad.example (held): spf_fail, scam_bait", StringComparison.Ordinal));
        Assert.Empty(view.GetLogicalDescendants().OfType<Button>());
    }

    [AvaloniaFact]
    public void Mailbox_view_shows_links_as_text_and_hostile_markup_literally()
    {
        const string model = """{"messages":[{"from":"a@x.example","subject":"<b>Hi</b>","receivedAt":"2026-11-30T08:00:00Z","text":"<img src=http://t.example/p.gif> body","links":["https://example.org/a"]}]}""";
        var view = View(MailPaneKinds.Mailbox, model, out var texts);

        Assert.Contains("<b>Hi</b>", texts);
        Assert.Contains("<img src=http://t.example/p.gif> body", texts);
        Assert.Contains("Link, not opened - example.org: https://example.org/a", texts);
        Assert.Empty(view.GetLogicalDescendants().OfType<Button>());
        Assert.Empty(view.GetLogicalDescendants().OfType<Image>());
    }

    [AvaloniaFact]
    public void Approval_view_shows_the_card_and_holds_no_action()
    {
        var view = View(MailPaneKinds.Approval, MailTestSupport.ApprovalModel, out var texts);

        Assert.Contains("From: agent@company.example", texts);
        Assert.Contains("To: a@example.org, b@example.org", texts);
        Assert.Contains("Subject: Quote", texts);
        Assert.Contains("Approval: appr-42", texts);
        Assert.Empty(view.GetLogicalDescendants().OfType<Button>());
    }

    [AvaloniaFact]
    public void Dns_view_shows_a_status_chip_per_row_and_the_fix()
    {
        _ = View(MailPaneKinds.Dns, MailTestSupport.DnsModel, out var texts);

        Assert.Contains("company.example: 1 pass, 1 warn, 1 fail, 1 not applicable", texts);
        Assert.Contains("Pass", texts);
        Assert.Contains("Fail", texts);
        Assert.Contains("Fix: Add a DMARC TXT record.", texts);
    }

    [AvaloniaTheory]
    [InlineData(MailPaneKinds.Quarantine, """{"digest":{"held":0,"released":0,"purged":0,"reported":0},"items":[]}""", "No quarantined mail.")]
    [InlineData(MailPaneKinds.Mailbox, """{"messages":[]}""", "No mail.")]
    [InlineData(MailPaneKinds.Dns, """{"rows":[]}""", "No DNS report yet.")]
    public void Empty_models_show_the_empty_text(string kind, string model, string expected)
    {
        _ = View(kind, model, out var texts);

        Assert.Contains(expected, texts);
    }

    [AvaloniaFact]
    public void A_model_missing_a_required_field_renders_the_generic_view()
    {
        _ = View(MailPaneKinds.Mailbox, """{"nope":1}""", out var texts);

        Assert.DoesNotContain("No mail.", texts);
        Assert.Contains(texts, t => t.Contains("nope", StringComparison.Ordinal));
    }
}
