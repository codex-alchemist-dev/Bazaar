using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.StatusIncidents.Tests;

/// <summary>Authoring rules of doc 77 section 6 and the authoring tests of section 18.</summary>
public sealed class IncidentServiceTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;

    private static NewIncident Request(string message = "We are looking into delays.") =>
        new("Delays", IncidentImpact.Minor, ["messaging"], message);

    [Fact]
    public async Task An_agent_may_not_draft_unless_the_operator_allows_it_and_may_never_publish()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();

        Assert.Equal(IncidentOutcome.Denied, (await rig.Service.CreateDraftAsync(Request(), Rig.AgentP, _ct)).Outcome);

        rig.Options.Current = rig.Options.Current with { AgentDraft = true };
        var draft = await rig.Service.CreateDraftAsync(Request(), Rig.AgentP, _ct);
        Assert.True(draft.IsOk);
        Assert.Equal(IncidentOrigin.Agent, draft.Incident!.Origin);
        Assert.Equal(IncidentOutcome.Denied, (await rig.Service.PublishAsync(draft.Incident.Id, Rig.AgentP, _ct)).Outcome);
        Assert.Empty(rig.SinkA.Bundles);
    }

    [Fact]
    public async Task Agent_service_and_system_principals_cannot_publish_even_when_granted_the_capability()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var created = await rig.Service.CreateDraftAsync(Request(), Rig.Staff, _ct);
        foreach (var who in new[] { Rig.AgentP, Principal.Service("status-incidents-kodo"), Principal.System("status-policy") })
        {
            rig.Caps.Grant(who, StatusCapabilities.IncidentPublish);

            Assert.Equal(IncidentOutcome.Denied, (await rig.Service.PublishAsync(created.Incident!.Id, who, _ct)).Outcome);
        }

        Assert.Equal(IncidentState.Draft, (await rig.Incidents.GetIncidentAsync(created.Incident!.Id, _ct))!.State);
    }

    [Fact]
    public async Task A_drafter_can_draft_but_not_publish()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();

        var created = await rig.Service.CreateDraftAsync(Request(), Rig.Drafter, _ct);

        Assert.True(created.IsOk);
        Assert.Equal(IncidentOutcome.Denied, (await rig.Service.PublishAsync(created.Incident!.Id, Rig.Drafter, _ct)).Outcome);
    }

    [Fact]
    public async Task A_user_without_any_capability_cannot_even_draft()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();

        Assert.Equal(IncidentOutcome.Denied, (await rig.Service.CreateDraftAsync(Request(), Principal.User("nobody"), _ct)).Outcome);
    }

    [Fact]
    public async Task Publish_under_owner_approval_waits_for_the_gate_and_sends_nothing_meanwhile()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Gate.Outcome = ApprovalOutcome.Pending;
        var created = await rig.Service.CreateDraftAsync(Request(), Rig.Staff, _ct);

        var result = await rig.Service.PublishAsync(created.Incident!.Id, Rig.Staff, _ct);

        Assert.Equal(IncidentOutcome.ApprovalPending, result.Outcome);
        Assert.Equal(1, rig.Gate.Calls);
        Assert.Equal(IncidentState.Draft, (await rig.Incidents.GetIncidentAsync(created.Incident.Id, _ct))!.State);
        Assert.Empty(rig.SinkA.Bundles);
    }

    [Fact]
    public async Task An_approval_by_an_agent_does_not_satisfy_owner_approval()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Gate.Outcome = ApprovalOutcome.Approved;
        rig.Gate.ApprovedBy = Rig.AgentP;
        var created = await rig.Service.CreateDraftAsync(Request(), Rig.Staff, _ct);

        var result = await rig.Service.PublishAsync(created.Incident!.Id, Rig.Staff, _ct);

        Assert.Equal(IncidentOutcome.Denied, result.Outcome);
        Assert.Empty(rig.SinkA.Bundles);
    }

    [Fact]
    public async Task With_the_default_gate_nothing_is_approved()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var created = await rig.Service.CreateDraftAsync(Request(), Rig.Staff, _ct);
        var service = new IncidentService(
            rig.Incidents, rig.Components, rig.Linter, rig.Options, rig.Caps, new DenyAllPublishApprovalGate(), new StatusAudit(rig.Audit, rig.Clock), rig.Clock, rig.Publisher);

        Assert.Equal(IncidentOutcome.Denied, (await service.PublishAsync(created.Incident!.Id, Rig.Staff, _ct)).Outcome);
    }

    [Fact]
    public async Task Capability_mode_publishes_directly_without_the_gate()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Options.Current = rig.Options.Current with { PublishApproval = PublishApprovalMode.Capability };
        rig.Gate.Outcome = ApprovalOutcome.Denied;

        _ = await rig.PublishedIncidentAsync();

        Assert.Equal(0, rig.Gate.Calls);
        Assert.Single(rig.SinkA.Bundles);
    }

    [Fact]
    public async Task Publish_writes_the_audit_entry_with_the_principal_and_no_body()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();

        _ = await rig.PublishedIncidentAsync("Delays", "We are looking into delays.");

        var entry = Assert.Single(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.IncidentPublish);
        Assert.Equal("user:staff", entry.Actor);
        Assert.DoesNotContain("looking into", entry.Payload, StringComparison.Ordinal);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.IncidentDraft && e.Actor == "user:staff");
    }

    [Fact]
    public async Task A_write_whose_audit_append_fails_is_refused()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Audit.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await rig.Service.CreateDraftAsync(Request(), Rig.Staff, _ct));

        Assert.Empty(await rig.Incidents.ListIncidentsAsync(_ct));
    }

    [Fact]
    public async Task Published_updates_are_immutable_and_a_correction_is_a_new_update()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var incident = await rig.PublishedIncidentAsync();

        var edit = await rig.Service.EditDraftUpdateAsync(incident.Id, 1, "Changed text.", Rig.Staff, _ct);
        var correction = await rig.Service.AddUpdateAsync(incident.Id, IncidentPhase.Identified, "Correction: the delays are in chat only.", Rig.Staff, _ct);
        var published = await rig.Service.PublishAsync(incident.Id, Rig.Staff, _ct);

        Assert.Equal(IncidentOutcome.Invalid, edit.Outcome);
        Assert.True(correction.IsOk);
        Assert.True(published.IsOk);
        var rows = await rig.Incidents.ListUpdatesAsync(incident.Id, _ct);
        Assert.Equal([1, 2], rows.Select(r => r.Seq));
        Assert.All(rows, r => Assert.Equal(UpdateState.Published, r.State));
    }

    [Fact]
    public async Task Draft_edits_are_new_revisions_and_the_old_one_is_kept()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var created = await rig.Service.CreateDraftAsync(Request("First wording."), Rig.Staff, _ct);

        Assert.True((await rig.Service.EditDraftUpdateAsync(created.Incident!.Id, 1, "Second wording.", Rig.Staff, _ct)).IsOk);
        Assert.True((await rig.Service.PublishAsync(created.Incident.Id, Rig.Staff, _ct)).IsOk);

        var rows = await rig.Incidents.ListUpdatesAsync(created.Incident.Id, _ct);
        Assert.Equal(["First wording.", "Second wording."], rows.Select(r => r.Message));
        Assert.Equal([UpdateState.Draft, UpdateState.Published], rows.Select(r => r.State));
        var bundle = (await rig.Publisher.PublishAsync(_ct)).Bundle!;
        var html = System.Text.Encoding.UTF8.GetString(bundle.Files.Single(f => f.Path == "index.html").Bytes.Span);
        Assert.Contains("Second wording.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("First wording.", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Redact_replaces_the_public_text_but_keeps_the_original_and_its_hash()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var incident = await rig.PublishedIncidentAsync("Delays", "Original wording that we regret.");
        var original = (await rig.Incidents.ListUpdatesAsync(incident.Id, _ct)).Single();

        var result = await rig.Service.RedactAsync(incident.Id, 1, "published in error", Rig.Staff, _ct);

        Assert.True(result.IsOk);
        var stored = (await rig.Incidents.ListUpdatesAsync(incident.Id, _ct)).Single();
        Assert.Equal(UpdateState.Redacted, stored.State);
        Assert.Equal("Original wording that we regret.", stored.Message);
        Assert.Equal(original.ContentHash, stored.ContentHash);
        var publicText = System.Text.Encoding.UTF8.GetString(rig.SinkA.Bundles[^1].Files.Single(f => f.Path == "index.html").Bytes.Span);
        Assert.Contains("[removed]", publicText, StringComparison.Ordinal);
        Assert.DoesNotContain("we regret", publicText, StringComparison.Ordinal);
        var entry = Assert.Single(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.IncidentRedact);
        Assert.Equal("user:staff", entry.Actor);
        Assert.Contains("published in error", entry.Payload, StringComparison.Ordinal);
        Assert.Contains(original.ContentHash, entry.Payload, StringComparison.Ordinal);
        Assert.Equal(IncidentOutcome.Denied, (await rig.Service.RedactAsync(incident.Id, 1, "x", Rig.Drafter, _ct)).Outcome);
    }

    [Fact]
    public async Task Templated_only_mode_refuses_free_text()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Options.Current = rig.Options.Current with { FreeText = FreeTextMode.TemplatedOnly };

        var free = await rig.Service.CreateDraftAsync(Request(), Rig.Staff, _ct);
        var templated = await rig.Service.CreateDraftAsync(
            new NewIncident(IncidentTemplates.Title, IncidentImpact.Minor, ["messaging"], IncidentTemplates.Investigating(["Messaging"])), Rig.Staff, _ct);

        Assert.Equal(IncidentOutcome.Invalid, free.Outcome);
        Assert.True(templated.IsOk);
    }

    [Fact]
    public async Task Unknown_components_and_empty_text_are_invalid()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();

        Assert.Equal(IncidentOutcome.Invalid, (await rig.Service.CreateDraftAsync(new NewIncident("T", IncidentImpact.Minor, ["nope"], "m"), Rig.Staff, _ct)).Outcome);
        Assert.Equal(IncidentOutcome.Invalid, (await rig.Service.CreateDraftAsync(new NewIncident("T", IncidentImpact.Minor, ["messaging"], " "), Rig.Staff, _ct)).Outcome);
    }

    [Fact]
    public async Task A_kodo_suggestion_is_deduplicated_and_a_resolved_suggestion_adds_a_template_resolved_draft()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var open = new IncidentSuggestion("fp", "kodo-1", IncidentImpact.Major, ["Messaging"], false);
        var kodo = StatusHeartbeatService.KodoService;

        var first = await rig.Service.SuggestDraftAsync(open, kodo, _ct);
        var second = await rig.Service.SuggestDraftAsync(open, kodo, _ct);
        var resolved = await rig.Service.SuggestDraftAsync(open with { Resolved = true }, kodo, _ct);

        Assert.Equal(first.Incident!.Id, second.Incident!.Id);
        Assert.Single(await rig.Incidents.ListIncidentsAsync(_ct));
        var rows = await rig.Incidents.ListUpdatesAsync(first.Incident.Id, _ct);
        Assert.Equal(2, rows.Count);
        Assert.Equal(IncidentTemplates.Resolved(["Messaging"]), rows[1].Message);
        Assert.True(resolved.IsOk);
        Assert.Equal(IncidentOutcome.Denied, (await rig.Service.SuggestDraftAsync(open, Rig.Staff, _ct)).Outcome);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.IncidentSuggested && e.Actor == "service:status-incidents-kodo");
    }

    [Fact]
    public async Task Policy_publish_needs_the_setting_the_delay_and_an_unhealthy_component_and_posts_only_the_template()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Signal("Messaging", SignalState.Outage);
        var kodo = StatusHeartbeatService.KodoService;
        var draft = await rig.Service.SuggestDraftAsync(new IncidentSuggestion("fp", "kodo-1", IncidentImpact.Major, ["Messaging"], false), kodo, _ct);
        var id = draft.Incident!.Id;

        Assert.Equal(IncidentOutcome.Denied, (await rig.Service.PolicyPublishAsync(id, _ct)).Outcome);

        rig.Options.Current = rig.Options.Current with { PolicyAutoPublish = true, DampingDegradedMinutes = 0, DampingOutageMinutes = 0 };
        Assert.Equal(IncidentOutcome.Denied, (await rig.Service.PolicyPublishAsync(id, _ct)).Outcome);

        for (var i = 0; i < 17; i++)
        {
            _ = await rig.Aggregator.EvaluateAsync(_ct);
            rig.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var published = await rig.Service.PolicyPublishAsync(id, _ct);

        Assert.True(published.IsOk, published.Outcome.ToString());
        Assert.Equal(IncidentState.Published, published.Incident!.State);
        var entry = Assert.Single(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.PolicyPublish);
        Assert.Equal("system:status-policy", entry.Actor);
        Assert.Contains("\"policyVersion\":\"1\"", entry.Payload, StringComparison.Ordinal);
        var html = System.Text.Encoding.UTF8.GetString(rig.SinkA.Bundles[^1].Files.Single(f => f.Path == "index.html").Bytes.Span);
        Assert.Contains(IncidentTemplates.Investigating(["Messaging"]), html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Policy_publish_refuses_text_a_person_edited()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Signal("Messaging", SignalState.Outage);
        rig.Options.Current = rig.Options.Current with { PolicyAutoPublish = true, DampingDegradedMinutes = 0, DampingOutageMinutes = 0 };
        var draft = await rig.Service.SuggestDraftAsync(
            new IncidentSuggestion("fp", "kodo-1", IncidentImpact.Major, ["Messaging"], false), StatusHeartbeatService.KodoService, _ct);
        Assert.True((await rig.Service.EditDraftUpdateAsync(draft.Incident!.Id, 1, "A person changed this.", Rig.Staff, _ct)).IsOk);
        for (var i = 0; i < 17; i++)
        {
            _ = await rig.Aggregator.EvaluateAsync(_ct);
            rig.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Equal(IncidentOutcome.Denied, (await rig.Service.PolicyPublishAsync(draft.Incident.Id, _ct)).Outcome);
    }

    [Fact]
    public async Task Publish_is_refused_when_signing_is_on_and_no_signer_is_bound_and_leaves_the_incident_a_draft()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var created = await rig.Service.CreateDraftAsync(Request(), Rig.Staff, _ct);
        rig.Options.Current = rig.Options.Current with { SignEnabled = true };

        var result = await rig.Service.PublishAsync(created.Incident!.Id, Rig.Staff, _ct);

        Assert.Equal(IncidentOutcome.Unavailable, result.Outcome);
        Assert.Equal(IncidentState.Draft, (await rig.Incidents.GetIncidentAsync(created.Incident.Id, _ct))!.State);
    }

    [Fact]
    public async Task Component_edits_need_the_capability_pass_the_linter_and_are_audited()
    {
        var rig = new Rig();
        var comp = new StatusComponent("billing", "Billing", 9);

        Assert.Equal(IncidentOutcome.Denied, await rig.Service.SetComponentAsync(comp, [], Rig.Staff, _ct));
        Assert.Equal(IncidentOutcome.Invalid, await rig.Service.SetComponentAsync(comp with { Id = "Bad Id" }, [], Rig.Owner, _ct));
        Assert.Equal(IncidentOutcome.LintBlocked, await rig.Service.SetComponentAsync(comp with { DisplayName = "Project Phoenix" }, [], Rig.Owner, _ct));
        Assert.Equal(IncidentOutcome.Ok, await rig.Service.SetComponentAsync(comp, [], Rig.Owner, _ct));
        Assert.Contains(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.ComponentSet && e.Actor == "user:owner");
    }
}
