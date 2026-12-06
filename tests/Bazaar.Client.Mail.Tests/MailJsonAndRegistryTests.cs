using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Mail.Panes;
using Bazaar.Client.Modules;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Mail.Tests;

public class MailJsonAndRegistryTests
{
    [Fact]
    public void Pane_kinds_match_the_contract_constants()
    {
        Assert.Equal("bazaar.mail.quarantine", PaneKinds.MailQuarantine);
        Assert.Equal("bazaar.mail.mailbox", PaneKinds.MailMailbox);
        Assert.Equal("bazaar.mail.approval", PaneKinds.MailApproval);
        Assert.Equal("bazaar.mail.dns", PaneKinds.MailDns);
        Assert.Equal([PaneKinds.MailQuarantine, PaneKinds.MailMailbox, PaneKinds.MailApproval, PaneKinds.MailDns], MailPaneKinds.All);
    }

    [Fact]
    public void Quarantine_round_trips_with_string_enums_and_matches_the_reader()
    {
        var model = JsonSerializer.Deserialize(MailTestSupport.QuarantineModel, MailJsonContext.Default.QuarantineModel)!;
        Assert.Equal(QuarantineState.Held, model.Items[0].State);
        Assert.Equal("2026-11-30", model.Digest.Date);

        var json = JsonSerializer.Serialize(model, MailJsonContext.Default.QuarantineModel);
        Assert.Contains("\"state\":\"held\"", json, StringComparison.Ordinal);
        Assert.Contains("\"state\":\"released\"", json, StringComparison.Ordinal);
        Assert.Equal(model.Digest.Held, JsonSerializer.Deserialize(json, MailJsonContext.Default.QuarantineModel)!.Digest.Held);

        var read = MailModelReader.ReadQuarantine(JsonElement.Parse(json));
        Assert.Equal(model.Items.Select(i => i.State), read.Items.Select(i => i.State));
        Assert.Equal(model.Digest.TopSenderDomains, read.Digest.TopSenderDomains);
    }

    [Fact]
    public void Dns_round_trips_with_server_style_enum_names()
    {
        var model = JsonSerializer.Deserialize(MailTestSupport.DnsModel, MailJsonContext.Default.MailDnsModel)!;
        var json = JsonSerializer.Serialize(model, MailJsonContext.Default.MailDnsModel);

        Assert.Contains("\"kind\":\"Spf\"", json, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"Pass\"", json, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"NotApplicable\"", json, StringComparison.Ordinal);
        Assert.Equal(model.Rows.Select(r => r.Status), MailModelReader.ReadDns(JsonElement.Parse(json)).Rows.Select(r => r.Status));
    }

    [Fact]
    public void Mailbox_and_approval_round_trip()
    {
        var mailbox = JsonSerializer.Deserialize(MailTestSupport.MailboxModel, MailJsonContext.Default.MailboxModel)!;
        var mailboxJson = JsonSerializer.Serialize(mailbox, MailJsonContext.Default.MailboxModel);
        Assert.Equal(mailbox.Messages.Count, MailModelReader.ReadMailbox(JsonElement.Parse(mailboxJson)).Messages.Count);

        var approval = JsonSerializer.Deserialize(MailTestSupport.ApprovalModel, MailJsonContext.Default.MailApprovalModel)!;
        var approvalJson = JsonSerializer.Serialize(approval, MailJsonContext.Default.MailApprovalModel);
        Assert.Equal("appr-42", MailModelReader.ReadApproval(JsonElement.Parse(approvalJson)).ApprovalId);
    }

    [Fact]
    public void Registry_composes_all_four_kinds_and_builds_their_view_models()
    {
        var registry = PaneRegistry.Compose(MailPanes.Modules);

        Assert.Equal(MailPaneKinds.All, registry.Kinds);
        Assert.IsType<QuarantinePaneViewModel>(registry.Create(MailTestSupport.Descriptor(MailPaneKinds.Quarantine, MailTestSupport.QuarantineModel)));
        Assert.IsType<MailboxPaneViewModel>(registry.Create(MailTestSupport.Descriptor(MailPaneKinds.Mailbox, MailTestSupport.MailboxModel)));
        Assert.IsType<MailApprovalPaneViewModel>(registry.Create(MailTestSupport.Descriptor(MailPaneKinds.Approval, MailTestSupport.ApprovalModel)));
        Assert.IsType<MailDnsPaneViewModel>(registry.Create(MailTestSupport.Descriptor(MailPaneKinds.Dns, MailTestSupport.DnsModel)));
    }

    [Theory]
    [InlineData(MailPaneKinds.Quarantine)]
    [InlineData(MailPaneKinds.Mailbox)]
    [InlineData(MailPaneKinds.Approval)]
    [InlineData(MailPaneKinds.Dns)]
    public void A_missing_required_field_falls_back_to_the_generic_view(string kind)
    {
        var reports = new List<string>();
        var registry = PaneRegistry.Compose(MailPanes.Modules, new PaneModuleContext { Report = reports.Add });

        var pane = registry.Create(MailTestSupport.Descriptor(kind, """{"unexpected":true}"""));

        Assert.IsType<GenericPaneViewModel>(pane);
        Assert.Equal(kind, pane.Kind);
        Assert.Single(reports);
    }

    [Fact]
    public void The_manifest_declares_the_four_kinds_and_loads_alone()
    {
        var module = new MailPaneModule();

        Assert.Equal(MailPaneKinds.All, module.Manifest.PaneKinds);
        Assert.Empty(module.Manifest.Commands);
        var loaded = ClientModuleHost.Load([module], ClientHostFacts.Current());
        Assert.Empty(loaded.Skipped);
    }
}
