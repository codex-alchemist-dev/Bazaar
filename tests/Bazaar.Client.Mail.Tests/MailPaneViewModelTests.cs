using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Mail.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Mail.Tests;

public class MailPaneViewModelTests
{
    private static string Quote(string text) => JsonSerializer.Serialize(text);

    // ---- quarantine ----

    [Fact]
    public void Quarantine_full_model_formats_digest_and_metadata_only_items()
    {
        var pane = new QuarantinePaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Quarantine, MailTestSupport.QuarantineModel));

        Assert.Equal(MailPaneKinds.Quarantine, pane.Kind);
        Assert.Equal("Quarantine", pane.Title);
        Assert.Equal("Digest 2026-11-30: 3 held, 1 released, 2 purged, 0 reported", pane.DigestSummary);
        Assert.Equal(["bad.example", "worse.example"], pane.TopSenderDomains.Select(d => d.Domain));
        Assert.Equal(2, pane.Items.Count);
        Assert.Equal("held", pane.Items[0].State);
        Assert.Equal("2026-11-30 09:15 UTC", pane.Items[0].ReceivedAt);
        Assert.Equal(["spf_fail", "scam_bait"], pane.Items[0].ReasonCodes);
        Assert.Contains("no reason code", pane.Items[1].Summary, StringComparison.Ordinal);
        Assert.False(pane.IsEmpty);
    }

    [Fact]
    public void Quarantine_optional_fields_may_be_missing()
    {
        var pane = new QuarantinePaneViewModel(MailTestSupport.Descriptor(
            MailPaneKinds.Quarantine, """{"digest":{"held":0,"released":0,"purged":0,"reported":0},"items":[]}"""));

        Assert.Null(pane.DigestDate);
        Assert.Empty(pane.TopSenderDomains);
        Assert.StartsWith("Digest:", pane.DigestSummary, StringComparison.Ordinal);
        Assert.True(pane.IsEmpty);
        Assert.Equal("No quarantined mail.", pane.EmptyText);
    }

    [Theory]
    [InlineData("""{"items":[]}""")]
    [InlineData("""{"digest":{"held":0,"released":0,"purged":0,"reported":0}}""")]
    [InlineData("""{"digest":{"held":0,"released":0,"purged":0},"items":[]}""")]
    [InlineData("""{"digest":{"held":-1,"released":0,"purged":0,"reported":0},"items":[]}""")]
    [InlineData("""{"digest":{"held":0,"released":0,"purged":0,"reported":0},"items":[{"senderDomain":"a.example","reasonCodes":[],"authResult":"none","receivedAt":"2026-11-30T09:15:00Z"}]}""")]
    [InlineData("""{"digest":{"held":0,"released":0,"purged":0,"reported":0},"items":[{"senderDomain":"a.example","reasonCodes":[],"authResult":"none","receivedAt":"2026-11-30T09:15:00Z","state":"deleted"}]}""")]
    [InlineData("""{"digest":{"held":0,"released":0,"purged":0,"reported":0},"items":[{"senderDomain":"a.example","reasonCodes":[],"authResult":"none","receivedAt":"2026-11-30T09:15:00Z","state":"1"}]}""")]
    [InlineData("""{"digest":{"held":0,"released":0,"purged":0,"reported":0},"items":[{"senderDomain":"a.example","reasonCodes":[],"authResult":"none","receivedAt":"soon","state":"held"}]}""")]
    [InlineData("[]")]
    public void Quarantine_missing_or_bad_required_field_raises(string model) =>
        Assert.Throws<PaneModelException>(() => new QuarantinePaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Quarantine, model)));

    [Fact]
    public void Quarantine_hostile_text_is_cleaned_and_lists_are_capped()
    {
        var items = string.Join(',', Enumerable.Range(0, MailText.MaxItems + 5).Select(_ =>
            """{"senderDomain":"evil\u202E.example<b>","reasonCodes":["x\u0000y"],"authResult":"pass\u001b[31m","receivedAt":"2026-11-30T09:15:00Z","state":"purged"}"""));
        var model = "{\"digest\":{\"held\":0,\"released\":0,\"purged\":1,\"reported\":0,\"date\":" + Quote(new string('d', 500)) + "},\"items\":[" + items + "]}";

        var pane = new QuarantinePaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Quarantine, model));

        Assert.Equal(MailText.MaxItems, pane.Items.Count);
        Assert.Equal(5, pane.HiddenItemCount);
        Assert.Equal("evil.example<b>", pane.Items[0].SenderDomain);
        Assert.Equal(["xy"], pane.Items[0].ReasonCodes);
        Assert.Equal("pass[31m", pane.Items[0].AuthResult);
        Assert.Equal(MailText.MaxToken, pane.DigestDate!.Length);
    }

    [Fact]
    public void Quarantine_model_has_no_body_member()
    {
        var names = typeof(QuarantineItem).GetProperties().Select(p => p.Name).Concat(typeof(QuarantineItemRow).GetProperties().Select(p => p.Name));

        Assert.DoesNotContain(names, n => n.Contains("Body", StringComparison.OrdinalIgnoreCase) || n.Contains("Text", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Subject", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            typeof(QuarantinePaneViewModel).GetMethods().Where(m => m.DeclaringType == typeof(QuarantinePaneViewModel) && !m.IsSpecialName),
            m => m.Name.Contains("Release", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("Purge", StringComparison.OrdinalIgnoreCase));
    }

    // ---- mailbox ----

    [Fact]
    public void Mailbox_full_model_shows_text_and_links_as_plain_text()
    {
        var pane = new MailboxPaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Mailbox, MailTestSupport.MailboxModel));

        Assert.Equal(2, pane.Messages.Count);
        var first = pane.Messages[0];
        Assert.Equal("Hello", first.Subject);
        Assert.Equal("Line one\nLine two", first.Text);
        Assert.Equal("example.org", first.Links[0].Host);
        Assert.Equal("example.org: https://example.org/a?b=1", first.Links[0].Display);
        Assert.False(first.Links[1].IsWebLink);
        Assert.Equal("(no subject)", pane.Messages[1].Subject);
        Assert.Empty(pane.Messages[1].Links);
        Assert.False(pane.IsEmpty);
    }

    [Fact]
    public void Mailbox_empty_list_is_an_empty_state()
    {
        var pane = new MailboxPaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Mailbox, """{"messages":[]}"""));

        Assert.True(pane.IsEmpty);
        Assert.Equal("No mail.", pane.EmptyText);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"messages":[{"subject":"s","receivedAt":"2026-11-30T08:00:00Z","text":"t"}]}""")]
    [InlineData("""{"messages":[{"from":"a","subject":"s","receivedAt":"2026-11-30T08:00:00Z"}]}""")]
    [InlineData("""{"messages":[{"from":"a","subject":"s","text":"t"}]}""")]
    [InlineData("""{"messages":[{"from":"a","subject":"s","receivedAt":"2026-11-30T08:00:00Z","text":"t","links":[5]}]}""")]
    [InlineData("""{"messages":"none"}""")]
    public void Mailbox_missing_or_bad_required_field_raises(string model) =>
        Assert.Throws<PaneModelException>(() => new MailboxPaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Mailbox, model)));

    [Fact]
    public void Mailbox_hostile_text_is_cleaned_and_capped()
    {
        var model = "{\"messages\":[{\"from\":" + Quote("a\u202E@x.example" + new string('f', 500))
            + ",\"subject\":" + Quote("<script>alert(1)</script>\u0000" + new string('s', 500))
            + ",\"receivedAt\":\"2026-11-30T08:00:00Z\",\"text\":" + Quote("<html><img src=http://t.example/p.gif>\u001b[2J" + new string('t', 30_000))
            + ",\"links\":[" + string.Join(',', Enumerable.Range(0, 25).Select(i => Quote($"https://x{i}.example/"))) + "]}]}";

        var message = new MailboxPaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Mailbox, model)).Messages[0];

        Assert.Equal(MailText.MaxAddress, message.From.Length);
        Assert.DoesNotContain('\u202E', message.From);
        Assert.Equal(MailText.MaxSubject, message.Subject.Length);
        Assert.StartsWith("<script>alert(1)</script>", message.Subject, StringComparison.Ordinal);
        Assert.Equal(MailText.MaxBody, message.Text.Length);
        Assert.StartsWith("<html><img src=http://t.example/p.gif>[2J", message.Text, StringComparison.Ordinal);
        Assert.Equal(MailText.MaxLinksPerMessage, message.Links.Count);
        Assert.Equal(5, message.HiddenLinkCount);
    }

    // ---- approval ----

    [Fact]
    public void Approval_full_model_formats_every_part()
    {
        var pane = new MailApprovalPaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Approval, MailTestSupport.ApprovalModel));

        Assert.Equal("agent@company.example", pane.From);
        Assert.Equal(["a@example.org", "b@example.org"], pane.Recipients);
        Assert.Equal("Quote", pane.Subject);
        Assert.Equal("Please find the quote.\nThanks", pane.Body);
        Assert.Equal("-- sent by an agent", pane.FooterPreview);
        Assert.Equal("The draft was written after reading untrusted mail.", pane.Reason);
        Assert.Equal("appr-42", pane.ApprovalId);
        Assert.False(pane.IsEmpty);
    }

    [Fact]
    public void Approval_id_is_optional()
    {
        var pane = new MailApprovalPaneViewModel(MailTestSupport.Descriptor(
            MailPaneKinds.Approval,
            """{"from":"f","recipients":[],"subject":"","body":"b","footerPreview":"p","reason":"r","approvalId":null}"""));

        Assert.Null(pane.ApprovalId);
        Assert.Equal("(no subject)", pane.Subject);
    }

    [Theory]
    [InlineData("""{"recipients":[],"subject":"s","body":"b","footerPreview":"p","reason":"r"}""")]
    [InlineData("""{"from":"f","subject":"s","body":"b","footerPreview":"p","reason":"r"}""")]
    [InlineData("""{"from":"f","recipients":["a"],"body":"b","footerPreview":"p","reason":"r"}""")]
    [InlineData("""{"from":"f","recipients":["a"],"subject":"s","footerPreview":"p","reason":"r"}""")]
    [InlineData("""{"from":"f","recipients":["a"],"subject":"s","body":"b","reason":"r"}""")]
    [InlineData("""{"from":"f","recipients":["a"],"subject":"s","body":"b","footerPreview":"p"}""")]
    [InlineData("""{"from":"f","recipients":"a","subject":"s","body":"b","footerPreview":"p","reason":"r"}""")]
    public void Approval_missing_required_field_raises(string model) =>
        Assert.Throws<PaneModelException>(() => new MailApprovalPaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Approval, model)));

    [Fact]
    public void Approval_hostile_text_is_cleaned_and_capped()
    {
        var model = "{\"from\":" + Quote("evil\u0000@x") + ",\"recipients\":[" + string.Join(',', Enumerable.Range(0, 120).Select(i => Quote($"r{i}@x.example\u202E")))
            + "],\"subject\":\"s\",\"body\":" + Quote(new string('b', 25_000)) + ",\"footerPreview\":" + Quote(new string('p', 5000))
            + ",\"reason\":" + Quote("run `rm -rf /` {{x}}\u001b") + ",\"approvalId\":" + Quote(new string('i', 200)) + "}";

        var pane = new MailApprovalPaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Approval, model));

        Assert.Equal("evil@x", pane.From);
        Assert.Equal(MailText.MaxRecipients, pane.Recipients.Count);
        Assert.Equal(20, pane.HiddenRecipientCount);
        Assert.DoesNotContain(pane.Recipients, r => r.Contains('\u202E', StringComparison.Ordinal));
        Assert.Equal(MailText.MaxBody, pane.Body.Length);
        Assert.Equal(MailText.MaxDetail, pane.FooterPreview.Length);
        Assert.Equal("run `rm -rf /` {{x}}", pane.Reason);
        Assert.Equal(MailText.MaxToken, pane.ApprovalId!.Length);
    }

    // ---- DNS ----

    [Fact]
    public void Dns_full_model_has_chips_fix_hints_and_a_summary()
    {
        var pane = new MailDnsPaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Dns, MailTestSupport.DnsModel));

        Assert.Equal("company.example", pane.Domain);
        Assert.Equal(["SPF", "DKIM", "DMARC", "PTR"], pane.Rows.Select(r => r.KindLabel));
        Assert.Equal(["Pass", "Warn", "Fail", "Not applicable"], pane.Rows.Select(r => r.StatusLabel));
        Assert.Null(pane.Rows[0].Fix);
        Assert.Equal("Publish the selector record.", pane.Rows[1].Fix);
        Assert.Equal("1 pass, 1 warn, 1 fail, 1 not applicable", pane.Summary);
    }

    [Fact]
    public void Dns_domain_is_optional_and_names_are_case_tolerant()
    {
        var pane = new MailDnsPaneViewModel(MailTestSupport.Descriptor(
            MailPaneKinds.Dns, """{"rows":[{"kind":"bulksender","status":"fail","detail":"d"}]}"""));

        Assert.Null(pane.Domain);
        Assert.Equal("Bulk sender", pane.Rows[0].KindLabel);
        Assert.Equal(MailDnsCheckStatus.Fail, pane.Rows[0].Status);
    }

    [Fact]
    public void Dns_empty_rows_is_an_empty_state()
    {
        var pane = new MailDnsPaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Dns, """{"rows":[]}"""));

        Assert.True(pane.IsEmpty);
        Assert.Equal("No DNS report yet.", pane.EmptyText);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"rows":[{"status":"Pass","detail":"d"}]}""")]
    [InlineData("""{"rows":[{"kind":"Spf","detail":"d"}]}""")]
    [InlineData("""{"rows":[{"kind":"Spf","status":"Pass"}]}""")]
    [InlineData("""{"rows":[{"kind":"Mx","status":"Pass","detail":"d"}]}""")]
    [InlineData("""{"rows":[{"kind":"Spf","status":"Great","detail":"d"}]}""")]
    [InlineData("""{"rows":[{"kind":"0","status":"0","detail":"d"}]}""")]
    [InlineData("""{"domain":5,"rows":[]}""")]
    public void Dns_missing_or_bad_required_field_raises(string model) =>
        Assert.Throws<PaneModelException>(() => new MailDnsPaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Dns, model)));

    [Fact]
    public void Dns_hostile_text_is_cleaned_and_rows_are_capped()
    {
        var rows = string.Join(',', Enumerable.Range(0, 30).Select(_ =>
            "{\"kind\":\"Spf\",\"status\":\"Warn\",\"detail\":" + Quote("v=spf1 \u202E<x>\u0000" + new string('d', 3000)) + ",\"fix\":" + Quote("fix\u001b[0m") + "}"));

        var pane = new MailDnsPaneViewModel(MailTestSupport.Descriptor(MailPaneKinds.Dns, "{\"domain\":\"a.example\\u0000\",\"rows\":[" + rows + "]}"));

        Assert.Equal("a.example", pane.Domain);
        Assert.Equal(MailText.MaxRows, pane.Rows.Count);
        Assert.Equal(MailText.MaxDetail, pane.Rows[0].Detail.Length);
        Assert.StartsWith("v=spf1 <x>", pane.Rows[0].Detail, StringComparison.Ordinal);
        Assert.Equal("fix[0m", pane.Rows[0].Fix);
    }
}
