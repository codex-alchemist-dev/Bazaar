using System.Net;
using System.Net.Http.Json;
using System.Text;
using Bazaar.Contracts.StatusIncidents;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.StatusIncidents.Http.Tests;

/// <summary>The status authoring routes over the real incident service, linter and aggregator: authentication, denial and the happy path of each route.</summary>
public sealed class StatusRouteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly StatusIncidentsContractsJsonContext _ctx = StatusIncidentsContractsJsonContext.Default;

    private static readonly Guid _someIncident = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static StringContent Empty => new("{}", Encoding.UTF8, "application/json");

    [Theory]
    [InlineData("GET", "status/overview")]
    [InlineData("GET", "status/maintenance")]
    [InlineData("POST", "status/incidents/11111111-1111-1111-1111-111111111111/lint")]
    [InlineData("PUT", "status/incidents/11111111-1111-1111-1111-111111111111/updates/1")]
    [InlineData("GET", "status/incidents/11111111-1111-1111-1111-111111111111/preview")]
    [InlineData("POST", "status/incidents/11111111-1111-1111-1111-111111111111/publish")]
    public async Task Every_route_refuses_an_unauthenticated_caller(string method, string path)
    {
        await using var rig = await StatusRig.StartAsync();
        var hasBody = method is "POST" or "PUT";

        var none = await rig.SendAsync(new HttpMethod(method), path, null, hasBody ? Empty : null);
        var bad = await rig.SendAsync(new HttpMethod(method), path, "no-such-token", hasBody ? Empty : null);

        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
    }

    [Theory]
    [InlineData("agent")]
    [InlineData("service")]
    public async Task Only_a_user_reaches_the_staff_routes_whatever_the_setting_for_agent_drafts(string token)
    {
        await using var rig = await StatusRig.StartAsync();
        rig.Caps.Grant(Principal.Agent(StatusRig.Agent.Id.ToString("N")), StatusCapabilities.IncidentPublish, StatusCapabilities.IncidentDraft);

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, StatusRoutes.Overview),
            (HttpMethod.Get, StatusRoutes.Maintenance),
            (HttpMethod.Post, StatusRoutes.Lint(_someIncident)),
            (HttpMethod.Put, StatusRoutes.Update(_someIncident, 1)),
            (HttpMethod.Get, StatusRoutes.Preview(_someIncident)),
            (HttpMethod.Post, StatusRoutes.Publish(_someIncident)),
        })
        {
            var response = await rig.SendAsync(method, path, token, method == HttpMethod.Get ? null : Empty);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(StatusTokens.ErrorDenied, (await response.Content.ReadFromJsonAsync(_ctx.StatusErrorDto, Ct))!.Error);
        }
    }

    [Fact]
    public async Task Overview_needs_a_status_capability()
    {
        await using var rig = await StatusRig.StartAsync();

        var response = await rig.SendAsync(HttpMethod.Get, StatusRoutes.Overview, "nobody");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Maintenance, "nobody")).StatusCode);
    }

    [Fact]
    public async Task A_viewer_sees_components_and_rights_but_no_drafts_or_sinks()
    {
        await using var rig = await StatusRig.StartAsync();
        await rig.DraftAsync();

        var overview = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Overview, "viewer")).Content.ReadFromJsonAsync(_ctx.StatusOverviewDto, Ct);

        Assert.Equal(["core-service", "messaging", "automation", "connectivity"], overview!.Components.Select(c => c.Id));
        Assert.Empty(overview.Drafts);
        Assert.Empty(overview.Sinks);
        Assert.Equal((false, false, false), (overview.Rights.CanDraft, overview.Rights.CanPublish, overview.Rights.CanManageComponents));
    }

    [Fact]
    public async Task A_running_maintenance_window_shows_its_components_as_maintenance()
    {
        await using var rig = await StatusRig.StartAsync();
        var now = rig.Clock.GetUtcNow();
        var window = await rig.Service.CreateMaintenanceDraftAsync(new NewMaintenance("Database upgrade", now.AddMinutes(-5), now.AddHours(1), ["messaging"]), StatusRig.P(StatusRig.Owner), Ct);
        Assert.True((await rig.Service.PublishMaintenanceAsync(window.Maintenance!.Id, StatusRig.P(StatusRig.Owner), Ct)).IsOk);

        var overview = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Overview, "viewer")).Content.ReadFromJsonAsync(_ctx.StatusOverviewDto, Ct);

        var messaging = Assert.Single(overview!.Components, c => c.Id == "messaging");
        Assert.Equal((StatusTokens.Maintenance, "scheduled maintenance"), (messaging.State, messaging.Reason));
        Assert.Equal(StatusTokens.Operational, Assert.Single(overview.Components, c => c.Id == "automation").State);
    }

    [Fact]
    public async Task A_manual_override_is_flagged()
    {
        await using var rig = await StatusRig.StartAsync();
        var set = await rig.Service.SetOverrideAsync("messaging", ComponentState.Outage, "planned", rig.Clock.GetUtcNow().AddHours(1), StatusRig.P(StatusRig.Owner), Ct);
        Assert.Equal(IncidentOutcome.Ok, set);

        var overview = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Overview, "owner")).Content.ReadFromJsonAsync(_ctx.StatusOverviewDto, Ct);

        var messaging = Assert.Single(overview!.Components, c => c.Id == "messaging");
        Assert.Equal((StatusTokens.Outage, true), (messaging.State, messaging.Overridden));
        Assert.Equal((true, true, true), (overview.Rights.CanDraft, overview.Rights.CanPublish, overview.Rights.CanManageComponents));
    }

    [Fact]
    public async Task A_drafter_sees_drafts_with_their_origin_but_not_the_sinks()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync("Delays", "We are looking into delays.");

        var overview = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Overview, "drafter")).Content.ReadFromJsonAsync(_ctx.StatusOverviewDto, Ct);

        var shown = Assert.Single(overview!.Drafts);
        Assert.Equal((draft.Id, StatusTokens.OriginUser), (shown.Id, shown.Origin));
        Assert.Equal(["Messaging"], shown.ComponentNames);
        var update = Assert.Single(shown.Updates);
        Assert.Equal((1, StatusTokens.Investigating, "We are looking into delays."), (update.Seq, update.Phase, update.Message));
        Assert.Empty(overview.Sinks);
        Assert.Equal((true, false, false), (overview.Rights.CanDraft, overview.Rights.CanPublish, overview.Rights.CanManageComponents));
        Assert.Equal((int)rig.Options.ValidForSeconds, overview.SnapshotValidForSeconds);
    }

    [Fact]
    public async Task A_publisher_sees_enabled_sinks_with_freshness_and_history_flag()
    {
        await using var rig = await StatusRig.StartAsync();
        var at = rig.Clock.GetUtcNow();
        await rig.Snapshots.SaveSinkStateAsync(new SinkState("a", null, at, 0, null), Ct);
        await rig.Snapshots.SaveSinkStateAsync(new SinkState("b", null, null, 3, "down"), Ct);

        var overview = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Overview, "publisher")).Content.ReadFromJsonAsync(_ctx.StatusOverviewDto, Ct);

        Assert.Equal(["a", "b"], overview!.Sinks.Select(s => s.SinkId));
        Assert.Equal((at, 0, false), (overview.Sinks[0].LastSuccessAt, overview.Sinks[0].ConsecutiveFailures, overview.Sinks[0].RetainsHistory));
        Assert.Equal((3, "down", true), (overview.Sinks[1].ConsecutiveFailures, overview.Sinks[1].LastErrorCode, overview.Sinks[1].RetainsHistory));
    }

    [Fact]
    public async Task Maintenance_lists_published_windows_to_viewers_and_drafts_only_to_authors()
    {
        await using var rig = await StatusRig.StartAsync();
        var start = rig.Clock.GetUtcNow().AddDays(1);
        var draft = await rig.Service.CreateMaintenanceDraftAsync(new NewMaintenance("Database upgrade", start, start.AddHours(2), ["messaging"]), StatusRig.P(StatusRig.Owner), Ct);
        var published = await rig.Service.CreateMaintenanceDraftAsync(new NewMaintenance("Network work", start.AddDays(1), start.AddDays(1).AddHours(1), ["connectivity"]), StatusRig.P(StatusRig.Owner), Ct);
        Assert.True((await rig.Service.PublishMaintenanceAsync(published.Maintenance!.Id, StatusRig.P(StatusRig.Owner), Ct)).IsOk);

        var asViewer = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Maintenance, "viewer")).Content.ReadFromJsonAsync(_ctx.MaintenanceLineDtoArray, Ct);
        var asDrafter = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Maintenance, "drafter")).Content.ReadFromJsonAsync(_ctx.MaintenanceLineDtoArray, Ct);

        Assert.Equal(["Network work"], asViewer!.Select(m => m.Title));
        Assert.Equal(new[] { draft.Maintenance!.Id, published.Maintenance!.Id }, asDrafter!.Select(m => m.Id));
        Assert.Equal(["Connectivity"], asViewer![0].ComponentNames);
    }

    [Fact]
    public async Task Live_lint_passes_clean_text_and_names_rules_without_echoing_the_match()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();

        var clean = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Lint(draft.Id), "drafter", StatusRig.Json(new LintRequestDto("We are looking into it."), _ctx.LintRequestDto));
        var blocked = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Lint(draft.Id), "drafter", StatusRig.Json(new LintRequestDto("Zorblax crashed on vm-7731"), _ctx.LintRequestDto));

        Assert.True((await clean.Content.ReadFromJsonAsync(_ctx.LintReportDto, Ct))!.Passed);
        var body = await blocked.Content.ReadAsStringAsync(Ct);
        var report = System.Text.Json.JsonSerializer.Deserialize(body, _ctx.LintReportDto)!;
        Assert.False(report.Passed);
        Assert.Contains(LintRules.AgentName, report.Rules);
        Assert.Contains(LintRules.InternalId, report.Rules);
        Assert.DoesNotContain("Zorblax", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("vm-7731", body, StringComparison.Ordinal);
        var entry = Assert.Single(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.LintBlocked);
        Assert.Equal(StatusRig.P(StatusRig.Drafter).ToString(), entry.Actor);
        Assert.DoesNotContain("Zorblax", entry.Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Live_lint_refuses_a_viewer_an_unknown_incident_and_a_bad_body()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();

        var viewer = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Lint(draft.Id), "viewer", StatusRig.Json(new LintRequestDto("x"), _ctx.LintRequestDto));
        var unknown = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Lint(_someIncident), "drafter", StatusRig.Json(new LintRequestDto("x"), _ctx.LintRequestDto));
        var blank = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Lint(draft.Id), "drafter", StatusRig.Json(new LintRequestDto("  "), _ctx.LintRequestDto));
        var malformed = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Lint(draft.Id), "drafter", new StringContent("{nope", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
    }

    [Fact]
    public async Task Saving_an_existing_draft_update_adds_a_revision_and_returns_the_draft()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();

        var response = await rig.SendAsync(HttpMethod.Put, StatusRoutes.Update(draft.Id, 1), "drafter", StatusRig.Json(new SaveUpdateDto(StatusTokens.Investigating, "Still looking into delays."), _ctx.SaveUpdateDto));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await response.Content.ReadFromJsonAsync(_ctx.DraftIncidentDto, Ct);
        Assert.Equal("Still looking into delays.", Assert.Single(saved!.Updates).Message);
        var revisions = (await rig.Incidents.ListUpdatesAsync(draft.Id, Ct)).Where(u => u.Seq == 1).ToList();
        Assert.Equal([1, 2], revisions.Select(r => r.Revision));
        Assert.Contains(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.IncidentUpdate && e.Actor == StatusRig.P(StatusRig.Drafter).ToString());
    }

    [Fact]
    public async Task Saving_the_next_seq_adds_an_update_and_any_other_seq_is_refused()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();

        var next = await rig.SendAsync(HttpMethod.Put, StatusRoutes.Update(draft.Id, 2), "drafter", StatusRig.Json(new SaveUpdateDto(StatusTokens.Identified, "We found the cause."), _ctx.SaveUpdateDto));
        var gap = await rig.SendAsync(HttpMethod.Put, StatusRoutes.Update(draft.Id, 9), "drafter", StatusRig.Json(new SaveUpdateDto(StatusTokens.Identified, "x"), _ctx.SaveUpdateDto));
        var phaseChange = await rig.SendAsync(HttpMethod.Put, StatusRoutes.Update(draft.Id, 1), "drafter", StatusRig.Json(new SaveUpdateDto(StatusTokens.Resolved, "x"), _ctx.SaveUpdateDto));
        var badPhase = await rig.SendAsync(HttpMethod.Put, StatusRoutes.Update(draft.Id, 1), "drafter", StatusRig.Json(new SaveUpdateDto("nonsense", "x"), _ctx.SaveUpdateDto));

        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal([1, 2], (await next.Content.ReadFromJsonAsync(_ctx.DraftIncidentDto, Ct))!.Updates.Select(u => u.Seq));
        Assert.Equal(HttpStatusCode.BadRequest, gap.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, phaseChange.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badPhase.StatusCode);
    }

    [Fact]
    public async Task Saving_is_refused_for_a_viewer_blocked_text_unknown_incident_and_a_published_update()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();

        var viewer = await rig.SendAsync(HttpMethod.Put, StatusRoutes.Update(draft.Id, 1), "viewer", StatusRig.Json(new SaveUpdateDto(StatusTokens.Investigating, "x"), _ctx.SaveUpdateDto));
        var blocked = await rig.SendAsync(HttpMethod.Put, StatusRoutes.Update(draft.Id, 1), "drafter", StatusRig.Json(new SaveUpdateDto(StatusTokens.Investigating, "Zorblax is down"), _ctx.SaveUpdateDto));
        var unknown = await rig.SendAsync(HttpMethod.Put, StatusRoutes.Update(_someIncident, 1), "drafter", StatusRig.Json(new SaveUpdateDto(StatusTokens.Investigating, "x"), _ctx.SaveUpdateDto));
        Assert.True((await rig.Service.PublishAsync(draft.Id, StatusRig.P(StatusRig.Owner), Ct)).IsOk);
        var published = await rig.SendAsync(HttpMethod.Put, StatusRoutes.Update(draft.Id, 1), "drafter", StatusRig.Json(new SaveUpdateDto(StatusTokens.Investigating, "Rewritten history"), _ctx.SaveUpdateDto));

        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
        var error = await blocked.Content.ReadFromJsonAsync(_ctx.StatusErrorDto, Ct);
        Assert.Equal(StatusTokens.ErrorLintBlocked, error!.Error);
        Assert.Equal([LintRules.AgentName], error.Rules!);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, published.StatusCode);
        Assert.DoesNotContain(await rig.Incidents.ListUpdatesAsync(draft.Id, Ct), u => u.Message == "Rewritten history");
    }

    [Fact]
    public async Task Preview_gives_the_public_text_a_stable_hash_and_a_diff_and_the_hash_follows_edits()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync("Delays", "We are looking into delays.");

        var first = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(draft.Id), "drafter")).Content.ReadFromJsonAsync(_ctx.PublishPreviewDto, Ct);
        var again = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(draft.Id), "drafter")).Content.ReadFromJsonAsync(_ctx.PublishPreviewDto, Ct);
        await rig.SendAsync(HttpMethod.Put, StatusRoutes.Update(draft.Id, 1), "drafter", StatusRig.Json(new SaveUpdateDto(StatusTokens.Investigating, "Delays continue."), _ctx.SaveUpdateDto));
        var edited = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(draft.Id), "drafter")).Content.ReadFromJsonAsync(_ctx.PublishPreviewDto, Ct);

        Assert.Equal(first!.ContentHash, again!.ContentHash);
        Assert.Matches("^[0-9a-f]{64}$", first.ContentHash);
        Assert.Equal("Delays\ninvestigating: We are looking into delays.", first.PublicText);
        Assert.Equal([("+", "Delays"), ("+", "investigating: We are looking into delays.")], first.Diff.Select(d => (d.Kind, d.Text)));
        Assert.Equal(rig.Clock.GetUtcNow().AddSeconds(rig.Options.ValidForSeconds), first.ValidUntil);
        Assert.NotEqual(first.ContentHash, edited!.ContentHash);
        Assert.Contains("Delays continue.", edited.PublicText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Preview_marks_what_is_already_public_as_unchanged()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();
        Assert.True((await rig.Service.PublishAsync(draft.Id, StatusRig.P(StatusRig.Owner), Ct)).IsOk);
        Assert.True((await rig.Service.AddUpdateAsync(draft.Id, IncidentPhase.Identified, "We found the cause.", StatusRig.P(StatusRig.Owner), Ct)).IsOk);

        var preview = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(draft.Id), "drafter")).Content.ReadFromJsonAsync(_ctx.PublishPreviewDto, Ct);

        Assert.Equal([(" ", "Delays"), (" ", "investigating: We are looking into delays."), ("+", "identified: We found the cause.")], preview!.Diff.Select(d => (d.Kind, d.Text)));
    }

    [Fact]
    public async Task Preview_is_refused_for_a_viewer_nothing_to_publish_an_unknown_incident_and_blocked_text()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();
        var plain = await rig.DraftAsync("Other", "Another notice.");
        Assert.True((await rig.Service.PublishAsync(plain.Id, StatusRig.P(StatusRig.Owner), Ct)).IsOk);

        var viewer = await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(draft.Id), "viewer");
        var nothing = await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(plain.Id), "drafter");
        var unknown = await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(_someIncident), "drafter");
        await rig.PlantUpdateAsync(draft.Id, 2, "vm-7731 is restarting");
        var blocked = await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(draft.Id), "drafter");

        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, nothing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
        var body = await blocked.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("vm-7731", body, StringComparison.Ordinal);
        Assert.Contains(LintRules.InternalId, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Publish_with_the_previewed_hash_publishes_and_audits_the_caller()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();
        var preview = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(draft.Id), "publisher")).Content.ReadFromJsonAsync(_ctx.PublishPreviewDto, Ct);

        var response = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(draft.Id), "publisher", StatusRig.Json(new PublishRequestDto(preview!.ContentHash), _ctx.PublishRequestDto));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var published = await response.Content.ReadFromJsonAsync(_ctx.DraftIncidentDto, Ct);
        Assert.Equal(draft.Id, published!.Id);
        Assert.Equal(IncidentState.Published, (await rig.Incidents.GetIncidentAsync(draft.Id, Ct))!.State);
        Assert.Equal(UpdateState.Published, (await rig.Incidents.ListUpdatesAsync(draft.Id, Ct)).Single().State);
        var entry = Assert.Single(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.IncidentPublish);
        Assert.Equal(StatusRig.P(StatusRig.Publisher).ToString(), entry.Actor);
        Assert.Equal(1, rig.Gate.Calls);
    }

    [Fact]
    public async Task Publish_refuses_a_hash_the_draft_no_longer_matches_and_publishes_nothing()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();
        var preview = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(draft.Id), "publisher")).Content.ReadFromJsonAsync(_ctx.PublishPreviewDto, Ct);
        // Someone edits the draft after the preview was shown.
        await rig.SendAsync(HttpMethod.Put, StatusRoutes.Update(draft.Id, 1), "drafter", StatusRig.Json(new SaveUpdateDto(StatusTokens.Investigating, "Changed after preview."), _ctx.SaveUpdateDto));

        var stale = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(draft.Id), "publisher", StatusRig.Json(new PublishRequestDto(preview!.ContentHash), _ctx.PublishRequestDto));
        var wrong = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(draft.Id), "publisher", StatusRig.Json(new PublishRequestDto(new string('0', 64)), _ctx.PublishRequestDto));

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(StatusTokens.ErrorStalePreview, (await stale.Content.ReadFromJsonAsync(_ctx.StatusErrorDto, Ct))!.Error);
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        Assert.Equal(IncidentState.Draft, (await rig.Incidents.GetIncidentAsync(draft.Id, Ct))!.State);
        Assert.Equal(0, rig.Gate.Calls);
        Assert.DoesNotContain(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.IncidentPublish);
    }

    [Fact]
    public async Task Publish_needs_the_publish_capability_before_it_says_anything_about_the_hash()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();
        var preview = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(draft.Id), "drafter")).Content.ReadFromJsonAsync(_ctx.PublishPreviewDto, Ct);

        var drafter = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(draft.Id), "drafter", StatusRig.Json(new PublishRequestDto(preview!.ContentHash), _ctx.PublishRequestDto));
        var drafterWrongHash = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(draft.Id), "drafter", StatusRig.Json(new PublishRequestDto("bad"), _ctx.PublishRequestDto));
        var viewer = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(draft.Id), "viewer", StatusRig.Json(new PublishRequestDto(preview.ContentHash), _ctx.PublishRequestDto));

        Assert.Equal(HttpStatusCode.Forbidden, drafter.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, drafterWrongHash.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        Assert.Equal(IncidentState.Draft, (await rig.Incidents.GetIncidentAsync(draft.Id, Ct))!.State);
    }

    [Fact]
    public async Task Publish_waits_for_owner_approval_and_is_refused_when_the_gate_denies()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();
        var preview = await (await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(draft.Id), "publisher")).Content.ReadFromJsonAsync(_ctx.PublishPreviewDto, Ct);
        var request = new PublishRequestDto(preview!.ContentHash);

        rig.Gate.Outcome = ApprovalOutcome.Pending;
        var pending = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(draft.Id), "publisher", StatusRig.Json(request, _ctx.PublishRequestDto));
        rig.Gate.Outcome = ApprovalOutcome.Denied;
        var denied = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(draft.Id), "publisher", StatusRig.Json(request, _ctx.PublishRequestDto));

        Assert.Equal(HttpStatusCode.Accepted, pending.StatusCode);
        Assert.Equal(StatusTokens.ErrorApprovalPending, (await pending.Content.ReadFromJsonAsync(_ctx.StatusErrorDto, Ct))!.Error);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(IncidentState.Draft, (await rig.Incidents.GetIncidentAsync(draft.Id, Ct))!.State);
    }

    [Fact]
    public async Task Publish_lints_again_and_blocks_text_the_deny_set_now_covers()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();
        await rig.PlantUpdateAsync(draft.Id, 2, "Zorblax is restarting");
        // The hash of the planted draft, as the route would compute it, so the hash check passes and the linter is what stops it.
        var hash = DraftHash(draft, ["We are looking into delays.", "Zorblax is restarting"]);

        var response = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(draft.Id), "publisher", StatusRig.Json(new PublishRequestDto(hash), _ctx.PublishRequestDto));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync(_ctx.StatusErrorDto, Ct);
        Assert.Equal([LintRules.AgentName], error!.Rules!);
        Assert.Equal(IncidentState.Draft, (await rig.Incidents.GetIncidentAsync(draft.Id, Ct))!.State);
    }

    [Fact]
    public async Task Publish_refuses_a_missing_body_an_empty_hash_and_an_unknown_incident()
    {
        await using var rig = await StatusRig.StartAsync();
        var draft = await rig.DraftAsync();

        var noBody = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(draft.Id), "publisher", new StringContent("garbage", Encoding.UTF8, "application/json"));
        var emptyHash = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(draft.Id), "publisher", StatusRig.Json(new PublishRequestDto(" "), _ctx.PublishRequestDto));
        var unknown = await rig.SendAsync(HttpMethod.Post, StatusRoutes.Publish(_someIncident), "publisher", StatusRig.Json(new PublishRequestDto("abc"), _ctx.PublishRequestDto));

        Assert.Equal(HttpStatusCode.BadRequest, noBody.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, emptyHash.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task With_no_stores_bound_every_route_answers_unavailable()
    {
        await using var rig = await StatusRig.StartAsync(storesBound: false);

        var overview = await rig.SendAsync(HttpMethod.Get, StatusRoutes.Overview, "owner");
        var maintenance = await rig.SendAsync(HttpMethod.Get, StatusRoutes.Maintenance, "owner");
        var preview = await rig.SendAsync(HttpMethod.Get, StatusRoutes.Preview(_someIncident), "owner");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, overview.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, maintenance.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, preview.StatusCode);
        Assert.Equal(StatusTokens.ErrorUnavailable, (await overview.Content.ReadFromJsonAsync(_ctx.StatusErrorDto, Ct))!.Error);
    }

    [Fact]
    public void The_manifest_is_an_optional_adapter_of_the_status_incidents_module()
    {
        var manifest = StatusIncidentsHttpComponent.ManifestDefinition;

        Assert.Equal("status-incidents-http", manifest.Id);
        Assert.Equal(ComponentKind.Adapter, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["status-incidents"], manifest.DependsOn);
        Assert.Contains("feature:status-incidents-http", manifest.Provides);
        Assert.False(string.IsNullOrWhiteSpace(manifest.Description));
    }

    private static string DraftHash(StatusIncident incident, string[] messages) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', new[] { incident.Title }.Concat(messages)))));
}
