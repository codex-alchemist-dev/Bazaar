using Bazaar.Server.Support.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.Support.Tests;

/// <summary>Filing, visibility, conversation, status, assignment and links for people (doc 77 sections 9.1 to 9.5).</summary>
public sealed class TicketServiceTests
{
    [Fact]
    public async Task A_member_files_a_ticket_and_it_starts_open_and_unassigned_with_the_body_as_message_one()
    {
        var rig = new Rig();

        var ticket = await rig.OpenAsync(Rig.Carol);

        Assert.Equal(TicketStatus.Open, ticket.Status);
        Assert.Null(ticket.AssignedTo);
        Assert.False(ticket.AgentOrigin);
        Assert.Equal(Rig.Carol, ticket.CreatedBy);
        var messages = await rig.Service.MessagesAsync(ticket.Id, Rig.Carol, rig.Ct);
        Assert.Equal("It does not work.", Assert.Single(messages).Body);
        Assert.Equal(1, rig.Counters.Get(SupportCounters.Created));
        Assert.Contains(rig.Log.Entries, e => e.Kind == SupportAuditKinds.TicketCreate && e.Actor == "user:carol");
    }

    [Fact]
    public async Task Bad_input_is_refused_as_data()
    {
        var rig = new Rig();

        Assert.Equal(TicketError.InvalidInput, (await rig.Service.CreateAsync(new NewTicket(TicketCategory.Problem, "  ", "x"), Rig.Carol, rig.Ct)).Error);
        Assert.Equal(TicketError.InvalidInput, (await rig.Service.CreateAsync(new NewTicket(TicketCategory.Problem, "line\nbreak", "x"), Rig.Carol, rig.Ct)).Error);
        Assert.Equal(TicketError.InvalidInput, (await rig.Service.CreateAsync(new NewTicket(TicketCategory.Problem, "ok", ""), Rig.Carol, rig.Ct)).Error);
        Assert.Equal(TicketError.InvalidInput, (await rig.Service.CreateAsync(new NewTicket(TicketCategory.Problem, "ok", new string('x', 8001)), Rig.Carol, rig.Ct)).Error);
        Assert.Equal(TicketError.InvalidInput, (await rig.Service.CreateAsync(new NewTicket((TicketCategory)99, "ok", "x"), Rig.Carol, rig.Ct)).Error);
    }

    [Fact]
    public async Task Only_people_with_the_file_capability_may_file_and_services_never_do()
    {
        var rig = new Rig();
        var stranger = Principal.User("stranger");

        Assert.Equal(TicketError.Forbidden, (await rig.Service.CreateAsync(new NewTicket(TicketCategory.Problem, "s", "b"), stranger, rig.Ct)).Error);
        Assert.Equal(TicketError.Forbidden, (await rig.Service.CreateAsync(new NewTicket(TicketCategory.Problem, "s", "b"), Principal.Service("kodo"), rig.Ct)).Error);
        Assert.Equal(TicketError.Forbidden, (await rig.Service.CreateAsync(new NewTicket(TicketCategory.Problem, "s", "b"), TicketService.AutoClosePrincipal, rig.Ct)).Error);
        Assert.Equal(3, rig.Counters.Get(SupportCounters.DeniedByRole));
    }

    [Fact]
    public async Task The_per_user_open_quota_applies()
    {
        var rig = new Rig();
        rig.Options.Current = new SupportOptions { UserMaxOpen = 2 };
        await rig.OpenAsync(Rig.Carol, "one");
        await rig.OpenAsync(Rig.Carol, "two");

        var third = await rig.Service.CreateAsync(new NewTicket(TicketCategory.Question, "three", "b"), Rig.Carol, rig.Ct);

        Assert.Equal(TicketError.QuotaExceeded, third.Error);
        Assert.True((await rig.Service.CreateAsync(new NewTicket(TicketCategory.Question, "dave's", "b"), Rig.Dave, rig.Ct)).Succeeded);
    }

    [Fact]
    public async Task Non_staff_see_only_their_own_tickets_and_staff_see_all()
    {
        var rig = new Rig();
        var carols = await rig.OpenAsync(Rig.Carol, "carol's");
        var daves = await rig.OpenAsync(Rig.Dave, "dave's");

        var carolSees = await rig.Service.ListAsync(new TicketQuery(), Rig.Carol, rig.Ct);
        var staffSees = await rig.Service.ListAsync(new TicketQuery(), Rig.Alice, rig.Ct);

        Assert.Equal([carols.Id], carolSees.Items.Select(t => t.Id));
        Assert.Equal(2, staffSees.Total);
        Assert.Contains(staffSees.Items, t => t.Id == daves.Id);
        Assert.Equal(TicketError.NotFound, (await rig.Service.GetAsync(daves.Id, Rig.Carol, rig.Ct)).Error);
        Assert.True((await rig.Service.GetAsync(daves.Id, Rig.Alice, rig.Ct)).Succeeded);
    }

    [Fact]
    public async Task A_read_all_holder_who_is_not_staff_sees_every_ticket_but_cannot_act_on_them()
    {
        var rig = new Rig();
        var auditor = Principal.User("auditor");
        rig.Caps.Grant(auditor, SupportCapabilities.ViewAll);
        var ticket = await rig.OpenAsync(Rig.Carol);

        var page = await rig.Service.ListAsync(new TicketQuery(), auditor, rig.Ct);
        var change = await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.Resolved, auditor, rig.Ct);

        Assert.Equal(1, page.Total);
        Assert.Equal(TicketError.Forbidden, change.Error);
    }

    [Fact]
    public async Task The_staff_queue_can_be_narrowed_to_unassigned_and_to_a_status()
    {
        var rig = new Rig();
        var a = await rig.OpenAsync(Rig.Carol, "a");
        await rig.OpenAsync(Rig.Dave, "b");
        await rig.Service.AssignAsync(a.Id, Rig.Alice, Rig.Alice, rig.Ct);

        var unassigned = await rig.Service.ListAsync(new TicketQuery(UnassignedOnly: true), Rig.Bob, rig.Ct);
        var mine = await rig.Service.ListAsync(new TicketQuery(AssignedTo: Rig.Alice), Rig.Alice, rig.Ct);
        var resolved = await rig.Service.ListAsync(new TicketQuery(Statuses: [TicketStatus.Resolved]), Rig.Alice, rig.Ct);

        Assert.Equal("b", Assert.Single(unassigned.Items).Subject);
        Assert.Equal("a", Assert.Single(mine.Items).Subject);
        Assert.Empty(resolved.Items);
    }

    [Fact]
    public async Task Internal_notes_never_reach_the_requester_and_the_requester_cannot_write_one()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);

        var note = await rig.Service.PostAsync(ticket.Id, new NewMessage("looks like the password reset bug", MessageVisibility.Internal), Rig.Alice, rig.Ct);
        var reply = await rig.Service.PostAsync(ticket.Id, new NewMessage("We are looking into it."), Rig.Alice, rig.Ct);
        var sneaky = await rig.Service.PostAsync(ticket.Id, new NewMessage("hidden", MessageVisibility.Internal), Rig.Carol, rig.Ct);

        Assert.True(note.Succeeded);
        Assert.True(reply.Succeeded);
        Assert.Equal(TicketError.Forbidden, sneaky.Error);
        var carolSees = await rig.Service.MessagesAsync(ticket.Id, Rig.Carol, rig.Ct);
        var staffSees = await rig.Service.MessagesAsync(ticket.Id, Rig.Alice, rig.Ct);
        Assert.DoesNotContain(carolSees, m => m.Visibility == MessageVisibility.Internal);
        Assert.Equal(2, carolSees.Count);
        Assert.Equal(3, staffSees.Count);
        Assert.Equal([1L, 2L, 3L], staffSees.Select(m => m.Seq));
    }

    [Fact]
    public async Task A_denied_conversation_read_throws_and_is_the_same_for_a_ticket_that_does_not_exist()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);

        await Assert.ThrowsAsync<TicketAccessDeniedException>(async () => await rig.Service.MessagesAsync(ticket.Id, Rig.Dave, rig.Ct));
        await Assert.ThrowsAsync<TicketAccessDeniedException>(async () => await rig.Service.MessagesAsync(TicketId.New(), Rig.Dave, rig.Ct));
        await Assert.ThrowsAsync<TicketAccessDeniedException>(async () => await rig.Service.LinksAsync(ticket.Id, Rig.Dave, rig.Ct));
        Assert.Equal(3, rig.Log.Entries.Count(e => e.Kind == SupportAuditKinds.ReadDenied));
        Assert.True(rig.Counters.Get(SupportCounters.DeniedByOwnership) >= 3);
    }

    [Fact]
    public async Task Someone_else_cannot_post_to_a_ticket_and_a_closed_ticket_takes_no_more_messages()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);

        Assert.Equal(TicketError.NotFound, (await rig.Service.PostAsync(ticket.Id, new NewMessage("hi"), Rig.Dave, rig.Ct)).Error);
        await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.Closed, Rig.Carol, rig.Ct);
        Assert.Equal(TicketError.Closed, (await rig.Service.PostAsync(ticket.Id, new NewMessage("hi"), Rig.Carol, rig.Ct)).Error);
    }

    [Fact]
    public async Task Staff_walk_the_lifecycle_and_resolved_can_go_back_to_in_progress_but_closed_is_final()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);

        Assert.Equal(TicketStatus.InProgress, (await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.InProgress, Rig.Alice, rig.Ct)).Ticket!.Status);
        var resolved = await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.Resolved, Rig.Alice, rig.Ct);
        Assert.Equal(TicketStatus.Resolved, resolved.Ticket!.Status);
        Assert.NotNull(resolved.Ticket.ResolvedAt);
        var back = await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.InProgress, Rig.Alice, rig.Ct);
        Assert.Equal(TicketStatus.InProgress, back.Ticket!.Status);
        Assert.Null(back.Ticket.ResolvedAt);
        Assert.Equal(TicketStatus.Closed, (await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.Closed, Rig.Alice, rig.Ct)).Ticket!.Status);

        Assert.Equal(TicketError.Closed, (await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.InProgress, Rig.Owner, rig.Ct)).Error);
        Assert.Equal(1, rig.Counters.Get(SupportCounters.Resolved));
        Assert.Equal(1, rig.Counters.Get(SupportCounters.Reopened));
        Assert.Equal(1, rig.Counters.Get(SupportCounters.Closed));
        Assert.Equal(1, rig.Counters.Get(SupportCounters.InvalidTransitions));
    }

    [Fact]
    public async Task An_illegal_transition_is_refused_and_counted()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);
        await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.InProgress, Rig.Alice, rig.Ct);

        var result = await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.Open, Rig.Alice, rig.Ct);

        Assert.Equal(TicketError.InvalidTransition, result.Error);
        Assert.Equal(1, rig.Counters.Get(SupportCounters.InvalidTransitions));
        Assert.Equal(TicketStatus.InProgress, (await rig.Service.GetAsync(ticket.Id, Rig.Alice, rig.Ct)).Ticket!.Status);
    }

    [Fact]
    public async Task The_requester_can_withdraw_but_cannot_resolve_and_a_stranger_cannot_touch_it()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);

        Assert.Equal(TicketError.Forbidden, (await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.Resolved, Rig.Carol, rig.Ct)).Error);
        Assert.Equal(TicketError.NotFound, (await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.Closed, Rig.Dave, rig.Ct)).Error);
        Assert.Equal(TicketStatus.Closed, (await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.Closed, Rig.Carol, rig.Ct)).Ticket!.Status);
    }

    [Fact]
    public async Task A_requesters_reply_on_a_resolved_ticket_sends_it_back_to_in_progress_and_a_staff_reply_does_not()
    {
        var rig = new Rig();
        var ticket = await rig.ResolveAsync(await rig.OpenAsync(Rig.Carol));

        await rig.Service.PostAsync(ticket.Id, new NewMessage("Glad that is sorted."), Rig.Alice, rig.Ct);
        Assert.Equal(TicketStatus.Resolved, (await rig.Service.GetAsync(ticket.Id, Rig.Alice, rig.Ct)).Ticket!.Status);
        await rig.Service.PostAsync(ticket.Id, new NewMessage("That did not fix it."), Rig.Carol, rig.Ct);

        var after = (await rig.Service.GetAsync(ticket.Id, Rig.Alice, rig.Ct)).Ticket!;
        Assert.Equal(TicketStatus.InProgress, after.Status);
        Assert.Equal(1, rig.Counters.Get(SupportCounters.Reopened));
    }

    [Fact]
    public async Task Staff_take_unassigned_tickets_and_release_their_own_but_not_a_colleagues()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);

        var taken = await rig.Service.AssignAsync(ticket.Id, Rig.Alice, Rig.Alice, rig.Ct);
        var bobTakes = await rig.Service.AssignAsync(ticket.Id, Rig.Bob, Rig.Bob, rig.Ct);
        var bobReleases = await rig.Service.AssignAsync(ticket.Id, null, Rig.Bob, rig.Ct);
        var released = await rig.Service.AssignAsync(ticket.Id, null, Rig.Alice, rig.Ct);

        Assert.Equal(Rig.Alice, taken.Ticket!.AssignedTo);
        Assert.Equal(TicketError.Forbidden, bobTakes.Error);
        Assert.Equal(TicketError.Forbidden, bobReleases.Error);
        Assert.Null(released.Ticket!.AssignedTo);
        Assert.Equal(2, rig.Counters.Get(SupportCounters.DeniedByOwnership));
        Assert.Equal(2, rig.Counters.Get(SupportCounters.Assigned));
        Assert.Contains(rig.Log.Entries, e => e.Kind == SupportAuditKinds.Assign && e.Actor == "user:alice");
    }

    [Fact]
    public async Task Taking_a_colleagues_ticket_needs_the_reassign_capability_which_the_owner_holds()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);
        await rig.Service.AssignAsync(ticket.Id, Rig.Alice, Rig.Alice, rig.Ct);

        var byOwner = await rig.Service.AssignAsync(ticket.Id, Rig.Bob, Rig.Owner, rig.Ct);

        Assert.Equal(Rig.Bob, byOwner.Ticket!.AssignedTo);
        Assert.Equal(1, rig.Counters.Get(SupportCounters.Reassigned));
        Assert.Contains(rig.Log.Entries, e => e.Kind == SupportAuditKinds.Reassign && e.Actor == "user:owner");
    }

    [Fact]
    public async Task Turning_the_owner_only_rule_off_lets_any_staff_member_reassign()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);
        await rig.Service.AssignAsync(ticket.Id, Rig.Alice, Rig.Alice, rig.Ct);
        rig.Options.Current = new SupportOptions { ReassignRequiresOwner = false };

        var result = await rig.Service.AssignAsync(ticket.Id, Rig.Bob, Rig.Bob, rig.Ct);

        Assert.Equal(Rig.Bob, result.Ticket!.AssignedTo);
    }

    [Fact]
    public async Task A_ticket_can_only_be_assigned_to_staff_and_never_when_closed_or_by_a_non_staff_member()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);

        Assert.Equal(TicketError.InvalidAssignee, (await rig.Service.AssignAsync(ticket.Id, Rig.Dave, Rig.Owner, rig.Ct)).Error);
        Assert.Equal(TicketError.InvalidAssignee, (await rig.Service.AssignAsync(ticket.Id, Rig.Charles, Rig.Owner, rig.Ct)).Error);
        Assert.Equal(TicketError.Forbidden, (await rig.Service.AssignAsync(ticket.Id, Rig.Carol, Rig.Carol, rig.Ct)).Error);
        await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.Closed, Rig.Alice, rig.Ct);
        Assert.Equal(TicketError.Closed, (await rig.Service.AssignAsync(ticket.Id, Rig.Alice, Rig.Alice, rig.Ct)).Error);
    }

    [Fact]
    public async Task An_edit_is_a_new_revision_and_every_revision_is_kept()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);

        var edit = await rig.Service.EditMessageAsync(ticket.Id, 1, "It does not work, error 42.", Rig.Carol, rig.Ct);
        var stranger = await rig.Service.EditMessageAsync(ticket.Id, 1, "tampered", Rig.Alice, rig.Ct);

        Assert.True(edit.Succeeded);
        Assert.Equal(2, edit.Message!.Revision);
        Assert.True(edit.Message.Edited);
        Assert.Equal(TicketError.Forbidden, stranger.Error);
        var all = await rig.Store.ListMessagesAsync(ticket.Id, rig.Ct);
        Assert.Equal(["It does not work.", "It does not work, error 42."], all.Select(m => m.Body));
        var shown = Assert.Single(await rig.Service.MessagesAsync(ticket.Id, Rig.Carol, rig.Ct));
        Assert.Equal("It does not work, error 42.", shown.Body);
        Assert.True(shown.Edited);
    }

    [Fact]
    public async Task A_refused_audit_append_refuses_the_write_and_leaves_state_alone()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol);
        rig.Log.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await rig.Service.CreateAsync(new NewTicket(TicketCategory.Problem, "another", "b"), Rig.Carol, rig.Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await rig.Service.ChangeStatusAsync(ticket.Id, TicketStatus.Resolved, Rig.Alice, rig.Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await rig.Service.PostAsync(ticket.Id, new NewMessage("hi"), Rig.Carol, rig.Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await rig.Service.AssignAsync(ticket.Id, Rig.Alice, Rig.Alice, rig.Ct));

        rig.Log.Fail = false;
        Assert.Equal(1, (await rig.Service.ListAsync(new TicketQuery(), Rig.Alice, rig.Ct)).Total);
        var unchanged = (await rig.Service.GetAsync(ticket.Id, Rig.Alice, rig.Ct)).Ticket!;
        Assert.Equal(TicketStatus.Open, unchanged.Status);
        Assert.Null(unchanged.AssignedTo);
        Assert.Single(await rig.Service.MessagesAsync(ticket.Id, Rig.Alice, rig.Ct));
    }

    [Fact]
    public async Task Audit_payloads_hold_ids_and_kinds_never_bodies()
    {
        var rig = new Rig();
        var ticket = await rig.OpenAsync(Rig.Carol, "Cannot sign in");
        await rig.Service.PostAsync(ticket.Id, new NewMessage("my password is hunter2"), Rig.Carol, rig.Ct);
        await rig.Service.AddLinkAsync(ticket.Id, TicketLinkKind.PullRequest, "owner/repo#123", Rig.Alice, rig.Ct);

        Assert.DoesNotContain(rig.Log.Entries, e => e.Payload.Contains("hunter2", StringComparison.Ordinal) || e.Payload.Contains("It does not work", StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Log.Entries, e => e.Payload.Contains("owner/repo", StringComparison.Ordinal));
        Assert.All(rig.Log.Entries, e => Assert.StartsWith("support.", e.Kind, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Events_go_to_sinks_with_the_subject_only_and_a_failing_sink_does_not_undo_the_change()
    {
        var rig = new Rig();
        rig.Sink.Throw = true;
        var ticket = await rig.OpenAsync(Rig.Carol, "Cannot sign in");
        rig.Sink.Throw = false;
        await rig.Service.PostAsync(ticket.Id, new NewMessage("secret details here"), Rig.Carol, rig.Ct);
        await rig.Service.AssignAsync(ticket.Id, Rig.Alice, Rig.Alice, rig.Ct);

        Assert.Equal([SupportEventKind.Message, SupportEventKind.Assigned], rig.Sink.Events.Select(e => e.Kind));
        Assert.All(rig.Sink.Events, e => Assert.Equal("Cannot sign in", e.Subject));
        Assert.DoesNotContain(rig.Sink.Events, e => e.ToString()!.Contains("secret details", StringComparison.Ordinal));
        Assert.Equal(TicketStatus.Open, (await rig.Service.GetAsync(ticket.Id, Rig.Alice, rig.Ct)).Ticket!.Status);
    }

    [Fact]
    public async Task Hostile_text_is_stored_as_given_and_never_interpreted()
    {
        var rig = new Rig();

        var ticket = await rig.OpenAsync(Rig.Carol, "<script>alert(1)</script>");

        Assert.Equal("<script>alert(1)</script>", ticket.Subject);
    }
}
