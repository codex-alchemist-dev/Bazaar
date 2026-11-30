using System.Net;
using System.Net.Http.Json;
using System.Text;
using Bazaar.Contracts.Support;
using Bazaar.Server.StatusIncidents.Abstractions;
using Bazaar.Server.Support.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.Support.Http.Tests;

/// <summary>The support routes over the real ticket service: authentication, denial, and the happy path of each route.</summary>
public sealed class SupportRouteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SupportContractsJsonContext _ctx = SupportContractsJsonContext.Default;

    private static async Task<TicketSummaryDto> OpenAsync(SupportRig rig, string token, string subject = "Cannot sign in", string category = SupportTokens.Problem, TicketLinkRefDto[]? links = null)
    {
        var response = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Tickets, token, SupportRig.Json(new NewTicketDto(category, subject, "It does not work.", links ?? []), _ctx.NewTicketDto));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var ticket = await response.Content.ReadFromJsonAsync(_ctx.TicketSummaryDto, Ct);
        Assert.NotNull(ticket);
        return ticket;
    }

    [Theory]
    [InlineData("GET", "support/access")]
    [InlineData("GET", "support/tickets")]
    [InlineData("POST", "support/tickets")]
    [InlineData("GET", "support/tickets/TKT-0123456789AB")]
    [InlineData("POST", "support/tickets/TKT-0123456789AB/messages")]
    [InlineData("POST", "support/tickets/TKT-0123456789AB/status")]
    [InlineData("POST", "support/tickets/TKT-0123456789AB/assign")]
    [InlineData("GET", "support/tickets/TKT-0123456789AB/links")]
    [InlineData("GET", "support/incidents/open")]
    public async Task Every_route_refuses_an_unauthenticated_caller(string method, string path)
    {
        await using var rig = await SupportRig.StartAsync();

        var none = await rig.SendAsync(new HttpMethod(method), path, null, method == "POST" ? new StringContent("{}", Encoding.UTF8, "application/json") : null);
        var bad = await rig.SendAsync(new HttpMethod(method), path, "no-such-token", method == "POST" ? new StringContent("{}", Encoding.UTF8, "application/json") : null);

        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
    }

    [Theory]
    [InlineData("GET", "support/access")]
    [InlineData("GET", "support/tickets")]
    [InlineData("POST", "support/tickets")]
    [InlineData("GET", "support/tickets/TKT-0123456789AB")]
    [InlineData("GET", "support/incidents/open")]
    public async Task A_service_caller_has_no_ticket_lane(string method, string path)
    {
        await using var rig = await SupportRig.StartAsync();

        var response = await rig.SendAsync(new HttpMethod(method), path, "service", method == "POST" ? new StringContent("{}", Encoding.UTF8, "application/json") : null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync(_ctx.SupportErrorDto, Ct);
        Assert.Equal(SupportTokens.ErrorDenied, error!.Error);
    }

    [Fact]
    public async Task Access_reports_staff_and_reassign_rights()
    {
        await using var rig = await SupportRig.StartAsync();

        var owner = await (await rig.SendAsync(HttpMethod.Get, SupportRoutes.Access, "owner")).Content.ReadFromJsonAsync(_ctx.SupportAccessDto, Ct);
        var staff = await (await rig.SendAsync(HttpMethod.Get, SupportRoutes.Access, "staff")).Content.ReadFromJsonAsync(_ctx.SupportAccessDto, Ct);
        var member = await (await rig.SendAsync(HttpMethod.Get, SupportRoutes.Access, "member")).Content.ReadFromJsonAsync(_ctx.SupportAccessDto, Ct);

        Assert.Equal((SupportRig.P(SupportRig.Owner).ToString(), true, true), (owner!.Me, owner.IsStaff, owner.CanReassign));
        Assert.Equal((true, false), (staff!.IsStaff, staff.CanReassign));
        Assert.Equal((SupportRig.P(SupportRig.Member).ToString(), false, false), (member!.Me, member.IsStaff, member.CanReassign));
    }

    [Fact]
    public async Task A_member_opens_a_ticket_and_the_audit_names_the_caller()
    {
        await using var rig = await SupportRig.StartAsync();

        var ticket = await OpenAsync(rig, "member");

        Assert.StartsWith("TKT-", ticket.Id, StringComparison.Ordinal);
        Assert.Equal((SupportTokens.Open, SupportTokens.Problem, SupportRig.P(SupportRig.Member).ToString(), false), (ticket.Status, ticket.Category, ticket.CreatedBy, ticket.AgentOrigin));
        var entry = Assert.Single(rig.Audit.Entries, e => e.Kind == SupportAuditKinds.TicketCreate);
        Assert.Equal(SupportRig.P(SupportRig.Member).ToString(), entry.Actor);
    }

    [Fact]
    public async Task Creating_refuses_a_bad_category_a_bad_link_a_missing_file_right_and_malformed_json()
    {
        await using var rig = await SupportRig.StartAsync();

        var badCategory = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Tickets, "member", SupportRig.Json(new NewTicketDto("nonsense", "s", "b", []), _ctx.NewTicketDto));
        var badLink = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Tickets, "member", SupportRig.Json(new NewTicketDto(SupportTokens.Problem, "s", "b", [new TicketLinkRefDto("NotAKind", "x")]), _ctx.NewTicketDto));
        var noFile = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Tickets, "nofile", SupportRig.Json(new NewTicketDto(SupportTokens.Problem, "s", "b", []), _ctx.NewTicketDto));
        var malformed = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Tickets, "member", new StringContent("{not json", Encoding.UTF8, "application/json"));
        var empty = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Tickets, "member", SupportRig.Json(new NewTicketDto(SupportTokens.Problem, "  ", "b", []), _ctx.NewTicketDto));

        Assert.Equal(HttpStatusCode.BadRequest, badCategory.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badLink.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, noFile.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Empty(rig.Audit.Entries);
    }

    [Fact]
    public async Task An_oversized_body_is_refused_as_data_not_read()
    {
        await using var rig = await SupportRig.StartAsync();
        var big = new string('x', 80 * 1024);

        var response = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Tickets, "member", SupportRig.Json(new NewTicketDto(SupportTokens.Problem, "s", big, []), _ctx.NewTicketDto));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(SupportTokens.ErrorInvalid, (await response.Content.ReadFromJsonAsync(_ctx.SupportErrorDto, Ct))!.Error);
    }

    [Fact]
    public async Task Listing_is_narrowed_to_own_tickets_for_a_member_and_whole_for_staff()
    {
        await using var rig = await SupportRig.StartAsync();
        var mine = await OpenAsync(rig, "member", "Mine");
        var theirs = await OpenAsync(rig, "other", "Theirs");

        var member = await (await rig.SendAsync(HttpMethod.Get, SupportRoutes.Tickets, "member")).Content.ReadFromJsonAsync(_ctx.TicketSummaryDtoArray, Ct);
        var staff = await (await rig.SendAsync(HttpMethod.Get, SupportRoutes.Tickets, "staff")).Content.ReadFromJsonAsync(_ctx.TicketSummaryDtoArray, Ct);
        // A member cannot widen the list by asking: the narrowing is the service's.
        var asked = await (await rig.SendAsync(HttpMethod.Get, SupportRoutes.Tickets + "?unassigned=true&limit=200", "member")).Content.ReadFromJsonAsync(_ctx.TicketSummaryDtoArray, Ct);

        Assert.Equal([mine.Id], member!.Select(t => t.Id));
        Assert.Equal([mine.Id], asked!.Select(t => t.Id));
        Assert.Equal(new[] { mine.Id, theirs.Id }.Order(), staff!.Select(t => t.Id).Order());
    }

    [Fact]
    public async Task Listing_filters_by_status_and_refuses_an_unknown_one()
    {
        await using var rig = await SupportRig.StartAsync();
        var a = await OpenAsync(rig, "member", "A");
        await OpenAsync(rig, "member", "B");
        var resolved = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Status(a.Id), "staff", SupportRig.Json(new ChangeStatusDto(SupportTokens.Resolved), _ctx.ChangeStatusDto));
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);

        var only = await (await rig.SendAsync(HttpMethod.Get, SupportRoutes.Tickets + "?status=resolved", "staff")).Content.ReadFromJsonAsync(_ctx.TicketSummaryDtoArray, Ct);
        var bad = await rig.SendAsync(HttpMethod.Get, SupportRoutes.Tickets + "?status=bogus", "staff");

        Assert.Equal([a.Id], only!.Select(t => t.Id));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task The_requester_reads_the_thread()
    {
        await using var rig = await SupportRig.StartAsync();
        var ticket = await OpenAsync(rig, "member");

        var response = await rig.SendAsync(HttpMethod.Get, SupportRoutes.Ticket(ticket.Id), "member");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var thread = await response.Content.ReadFromJsonAsync(_ctx.TicketThreadDto, Ct);
        Assert.Equal(ticket.Id, thread!.Ticket.Id);
        var message = Assert.Single(thread.Messages);
        Assert.Equal(("It does not work.", false, 1), (message.Body, message.Internal, message.Revision));
    }

    [Fact]
    public async Task A_denied_thread_read_is_the_same_404_as_a_missing_ticket_and_leaks_nothing()
    {
        await using var rig = await SupportRig.StartAsync();
        var ticket = await OpenAsync(rig, "member", "Private subject line");

        var denied = await rig.SendAsync(HttpMethod.Get, SupportRoutes.Ticket(ticket.Id), "other");
        var missing = await rig.SendAsync(HttpMethod.Get, SupportRoutes.Ticket("TKT-0123456789AB"), "other");
        var malformed = await rig.SendAsync(HttpMethod.Get, "support/tickets/not-a-ticket", "other");
        var deniedLinks = await rig.SendAsync(HttpMethod.Get, SupportRoutes.Links(ticket.Id), "other");

        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deniedLinks.StatusCode);
        var deniedBody = await denied.Content.ReadAsStringAsync(Ct);
        Assert.Equal(await missing.Content.ReadAsStringAsync(Ct), deniedBody);
        Assert.DoesNotContain("Private subject line", deniedBody, StringComparison.Ordinal);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == SupportAuditKinds.ReadDenied && e.Actor == SupportRig.P(SupportRig.Other).ToString());
    }

    [Fact]
    public async Task Internal_notes_reach_staff_and_never_the_requester()
    {
        await using var rig = await SupportRig.StartAsync();
        var ticket = await OpenAsync(rig, "member");

        var note = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Messages(ticket.Id), "staff", SupportRig.Json(new PostMessageDto("staff only secret note", true), _ctx.PostMessageDto));
        var reply = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Messages(ticket.Id), "staff", SupportRig.Json(new PostMessageDto("public reply", false), _ctx.PostMessageDto));
        var asRequester = await (await rig.SendAsync(HttpMethod.Get, SupportRoutes.Ticket(ticket.Id), "member")).Content.ReadAsStringAsync(Ct);
        var asStaff = await (await rig.SendAsync(HttpMethod.Get, SupportRoutes.Ticket(ticket.Id), "staff")).Content.ReadFromJsonAsync(_ctx.TicketThreadDto, Ct);

        Assert.Equal(HttpStatusCode.Created, note.StatusCode);
        Assert.True((await note.Content.ReadFromJsonAsync(_ctx.TicketMessageDto, Ct))!.Internal);
        Assert.Equal(HttpStatusCode.Created, reply.StatusCode);
        Assert.DoesNotContain("staff only secret note", asRequester, StringComparison.Ordinal);
        Assert.Contains("public reply", asRequester, StringComparison.Ordinal);
        Assert.Contains(asStaff!.Messages, m => m.Internal && m.Body == "staff only secret note");
    }

    [Fact]
    public async Task A_requester_cannot_write_an_internal_note_and_a_stranger_cannot_post()
    {
        await using var rig = await SupportRig.StartAsync();
        var ticket = await OpenAsync(rig, "member");

        var internalNote = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Messages(ticket.Id), "member", SupportRig.Json(new PostMessageDto("x", true), _ctx.PostMessageDto));
        var stranger = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Messages(ticket.Id), "other", SupportRig.Json(new PostMessageDto("x", false), _ctx.PostMessageDto));
        var noBody = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Messages(ticket.Id), "member", new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Forbidden, internalNote.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noBody.StatusCode);
    }

    [Fact]
    public async Task Status_changes_follow_the_lifecycle_and_roles()
    {
        await using var rig = await SupportRig.StartAsync();
        var ticket = await OpenAsync(rig, "member");

        var memberResolve = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Status(ticket.Id), "member", SupportRig.Json(new ChangeStatusDto(SupportTokens.Resolved), _ctx.ChangeStatusDto));
        var staffResolve = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Status(ticket.Id), "staff", SupportRig.Json(new ChangeStatusDto(SupportTokens.Resolved), _ctx.ChangeStatusDto));
        var reopen = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Status(ticket.Id), "member", SupportRig.Json(new ChangeStatusDto(SupportTokens.InProgress), _ctx.ChangeStatusDto));
        var close = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Status(ticket.Id), "member", SupportRig.Json(new ChangeStatusDto(SupportTokens.Closed), _ctx.ChangeStatusDto));
        var afterClose = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Status(ticket.Id), "staff", SupportRig.Json(new ChangeStatusDto(SupportTokens.Open), _ctx.ChangeStatusDto));
        var bad = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Status(ticket.Id), "staff", SupportRig.Json(new ChangeStatusDto("sideways"), _ctx.ChangeStatusDto));

        Assert.Equal(HttpStatusCode.Forbidden, memberResolve.StatusCode);
        Assert.Equal(HttpStatusCode.OK, staffResolve.StatusCode);
        Assert.Equal(SupportTokens.Resolved, (await staffResolve.Content.ReadFromJsonAsync(_ctx.TicketSummaryDto, Ct))!.Status);
        Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, afterClose.StatusCode);
        Assert.Equal("closed", (await afterClose.Content.ReadFromJsonAsync(_ctx.SupportErrorDto, Ct))!.Error);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == SupportAuditKinds.Status && e.Actor == SupportRig.P(SupportRig.Staff).ToString());
    }

    [Fact]
    public async Task Assignment_is_staff_work_and_taking_a_colleagues_ticket_needs_the_reassign_right()
    {
        await using var rig = await SupportRig.StartAsync();
        var ticket = await OpenAsync(rig, "member");
        var staff = SupportRig.P(SupportRig.Staff).ToString();
        var owner = SupportRig.P(SupportRig.Owner).ToString();

        var memberTake = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Assign(ticket.Id), "member", SupportRig.Json(new AssignDto(SupportRig.P(SupportRig.Member).ToString()), _ctx.AssignDto));
        var take = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Assign(ticket.Id), "staff", SupportRig.Json(new AssignDto(staff), _ctx.AssignDto));
        var giveAway = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Assign(ticket.Id), "staff", SupportRig.Json(new AssignDto(owner), _ctx.AssignDto));
        var ownerMoves = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Assign(ticket.Id), "owner", SupportRig.Json(new AssignDto(owner), _ctx.AssignDto));
        var malformed = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Assign(ticket.Id), "owner", SupportRig.Json(new AssignDto("not a principal"), _ctx.AssignDto));
        var unassign = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Assign(ticket.Id), "owner", SupportRig.Json(new AssignDto(null), _ctx.AssignDto));

        Assert.Equal(HttpStatusCode.Forbidden, memberTake.StatusCode);
        Assert.Equal(HttpStatusCode.OK, take.StatusCode);
        Assert.Equal(staff, (await take.Content.ReadFromJsonAsync(_ctx.TicketSummaryDto, Ct))!.AssignedTo);
        Assert.Equal(HttpStatusCode.Forbidden, giveAway.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ownerMoves.StatusCode);
        Assert.Equal(owner, (await ownerMoves.Content.ReadFromJsonAsync(_ctx.TicketSummaryDto, Ct))!.AssignedTo);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, unassign.StatusCode);
        Assert.Null((await unassign.Content.ReadFromJsonAsync(_ctx.TicketSummaryDto, Ct))!.AssignedTo);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == SupportAuditKinds.Reassign);
    }

    [Fact]
    public async Task Link_chips_resolve_per_viewer_and_a_hidden_target_carries_no_content()
    {
        ITicketLinkResolver[] resolvers =
        [
            new FixedResolver(TicketLinkKind.PullRequest, new LinkResolution("PR title", "bazaar://pr/1", true)),
            new FixedResolver(TicketLinkKind.Gc, new LinkResolution("Secret planning chat", "bazaar://gc/9", false)),
        ];
        await using var rig = await SupportRig.StartAsync(resolvers);
        var ticket = await OpenAsync(rig, "member", links: [new TicketLinkRefDto("PullRequest", "owner/repo#1"), new TicketLinkRefDto("Gc", "gc-private-id")]);

        var chips = await (await rig.SendAsync(HttpMethod.Get, SupportRoutes.Links(ticket.Id), "member")).Content.ReadFromJsonAsync(_ctx.TicketLinkChipDtoArray, Ct);
        var thread = await (await rig.SendAsync(HttpMethod.Get, SupportRoutes.Ticket(ticket.Id), "member")).Content.ReadAsStringAsync(Ct);

        var open = Assert.Single(chips!, c => c.Kind == "PullRequest");
        Assert.Equal(("owner/repo#1", "PR title", true), (open.Reference, open.Title, open.CanOpen));
        var hidden = Assert.Single(chips!, c => c.Kind == "Gc");
        Assert.False(hidden.CanOpen);
        Assert.Equal(string.Empty, hidden.Reference);
        Assert.DoesNotContain("Secret planning chat", thread, StringComparison.Ordinal);
        Assert.DoesNotContain("gc-private-id", thread, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_files_only_its_lane_and_cannot_resolve_its_own_ticket()
    {
        await using var rig = await SupportRig.StartAsync();

        var wrongLane = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Tickets, "agent", SupportRig.Json(new NewTicketDto(SupportTokens.Problem, "s", "b", []), _ctx.NewTicketDto));
        var ticket = await OpenAsync(rig, "agent", "Broken VM", SupportTokens.PlatformProblem);
        var resolve = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Status(ticket.Id), "agent", SupportRig.Json(new ChangeStatusDto(SupportTokens.Resolved), _ctx.ChangeStatusDto));

        Assert.Equal(HttpStatusCode.Forbidden, wrongLane.StatusCode);
        Assert.True(ticket.AgentOrigin);
        Assert.Equal(HttpStatusCode.Forbidden, resolve.StatusCode);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == SupportAuditKinds.AgentFile);
    }

    [Fact]
    public async Task Open_incidents_list_only_published_ones_and_need_the_file_right()
    {
        await using var rig = await SupportRig.StartAsync();
        var owner = Principal.User("owner");
        await rig.Incidents.SaveIncidentAsync(Incident("Messaging delays", IncidentState.Published, IncidentPhase.Identified, owner), Ct);
        await rig.Incidents.SaveIncidentAsync(Incident("Hidden draft", IncidentState.Draft, IncidentPhase.Investigating, owner), Ct);
        await rig.Incidents.SaveIncidentAsync(Incident("Old news", IncidentState.Resolved, IncidentPhase.Resolved, owner), Ct);

        var response = await rig.SendAsync(HttpMethod.Get, SupportRoutes.OpenIncidents, "member");
        var denied = await rig.SendAsync(HttpMethod.Get, SupportRoutes.OpenIncidents, "nofile");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var incidents = await response.Content.ReadFromJsonAsync(_ctx.KnownIncidentDtoArray, Ct);
        Assert.Equal([new KnownIncidentDto("Messaging delays", "identified")], incidents!);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task Open_incidents_answer_unavailable_when_the_status_module_is_not_installed()
    {
        await using var rig = await SupportRig.StartAsync(withIncidentStore: false);

        var response = await rig.SendAsync(HttpMethod.Get, SupportRoutes.OpenIncidents, "member");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(SupportTokens.ErrorUnavailable, (await response.Content.ReadFromJsonAsync(_ctx.SupportErrorDto, Ct))!.Error);
    }

    [Fact]
    public async Task With_no_ticket_store_bound_every_ticket_route_answers_unavailable()
    {
        await using var rig = await SupportRig.StartAsync(storeBound: false);

        var list = await rig.SendAsync(HttpMethod.Get, SupportRoutes.Tickets, "member");
        var create = await rig.SendAsync(HttpMethod.Post, SupportRoutes.Tickets, "member", SupportRig.Json(new NewTicketDto(SupportTokens.Problem, "s", "b", []), _ctx.NewTicketDto));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, list.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, create.StatusCode);
    }

    [Fact]
    public void The_manifest_is_an_optional_adapter_of_the_support_module()
    {
        var manifest = SupportHttpComponent.ManifestDefinition;

        Assert.Equal("support-http", manifest.Id);
        Assert.Equal(ComponentKind.Adapter, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["support"], manifest.DependsOn);
        Assert.Equal(["status-incidents"], manifest.SoftDependsOn);
        Assert.Contains("feature:support-http", manifest.Provides);
        Assert.False(string.IsNullOrWhiteSpace(manifest.Description));
    }

    private static StatusIncident Incident(string title, IncidentState state, IncidentPhase phase, Principal by) =>
        new(Guid.NewGuid(), title, phase, IncidentImpact.Minor, state, IncidentOrigin.User, null, by, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, ["messaging"]);
}
