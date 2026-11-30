using Bazaar.Server.Support.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.Support.Tests;

/// <summary>Typed links through owning modules, reasons for doc 72, and the auto-close sweep (doc 77 sections 9.4 and 9.8).</summary>
public sealed class LinkAndSweepTests
{
    private static Rig WithResolvers(params ITicketLinkResolver[] resolvers) => new(resolvers);

    [Fact]
    public async Task A_link_resolves_through_the_owning_module_and_a_missing_resolver_shows_the_raw_reference()
    {
        var rig = WithResolvers(new FakeResolver(TicketLinkKind.PullRequest, (r, _) => new LinkResolution("Fix sign-in (" + r + ")", "bazaar://pr/" + r, true)));
        var ticket = await rig.OpenAsync(Rig.Carol);
        await rig.Service.AddLinkAsync(ticket.Id, TicketLinkKind.PullRequest, "owner/repo#123", Rig.Alice, rig.Ct);
        await rig.Service.AddLinkAsync(ticket.Id, TicketLinkKind.CrashReport, "crash-77", Rig.Alice, rig.Ct);

        var links = await rig.Service.LinksAsync(ticket.Id, Rig.Alice, rig.Ct);

        var pr = links.Single(l => l.Link.Kind == TicketLinkKind.PullRequest);
        Assert.True(pr.Resolved);
        Assert.True(pr.CanOpen);
        Assert.Equal("Fix sign-in (owner/repo#123)", pr.Title);
        Assert.Equal("bazaar://pr/owner/repo#123", pr.DeepLink);
        var crash = links.Single(l => l.Link.Kind == TicketLinkKind.CrashReport);
        Assert.False(crash.Resolved);
        Assert.Equal("crash-77", crash.Title);
        Assert.Null(crash.DeepLink);
    }

    [Fact]
    public async Task A_link_the_viewer_may_not_open_hides_the_title_whatever_the_resolver_said()
    {
        var rig = WithResolvers(new FakeResolver(TicketLinkKind.Gc, (_, _) => new LinkResolution("DM between the owner and Charles", "bazaar://gc/1", false)));
        var ticket = await rig.OpenAsync(Rig.Carol);
        await rig.Service.AddLinkAsync(ticket.Id, TicketLinkKind.Gc, "gc-1", Rig.Alice, rig.Ct);

        var link = Assert.Single(await rig.Service.LinksAsync(ticket.Id, Rig.Alice, rig.Ct));

        Assert.False(link.CanOpen);
        Assert.Equal("Linked to a private conversation", link.Title);
        Assert.Null(link.DeepLink);
    }

    [Fact]
    public async Task A_resolver_that_fails_never_breaks_the_ticket_view()
    {
        var rig = WithResolvers(new FakeResolver(TicketLinkKind.KodoAlert, (_, _) => throw new InvalidOperationException("kodo down")));
        var ticket = await rig.OpenAsync(Rig.Carol);
        await rig.Service.AddLinkAsync(ticket.Id, TicketLinkKind.KodoAlert, "alert-9", Rig.Alice, rig.Ct);

        var link = Assert.Single(await rig.Service.LinksAsync(ticket.Id, Rig.Alice, rig.Ct));

        Assert.False(link.Resolved);
        Assert.Equal("alert-9", link.Title);
    }

    [Fact]
    public async Task Links_are_staff_work_the_requester_sees_only_links_they_added_and_duplicates_collapse()
    {
        var rig = new Rig();
        var created = await rig.Service.CreateAsync(
            new NewTicket(TicketCategory.Problem, "Crash on start", "It crashes.", [new NewTicketLink(TicketLinkKind.CrashReport, "crash-1")]), Rig.Carol, rig.Ct);
        var id = created.Ticket!.Id;

        Assert.Equal(TicketError.Forbidden, (await rig.Service.AddLinkAsync(id, TicketLinkKind.KodoIncident, "inc-1", Rig.Carol, rig.Ct)).Error);
        await rig.Service.AddLinkAsync(id, TicketLinkKind.KodoIncident, "inc-1", Rig.Alice, rig.Ct);
        await rig.Service.AddLinkAsync(id, TicketLinkKind.KodoIncident, "inc-1", Rig.Bob, rig.Ct);

        Assert.Equal(["crash-1"], (await rig.Service.LinksAsync(id, Rig.Carol, rig.Ct)).Select(l => l.Link.Ref));
        Assert.Equal(["crash-1", "inc-1"], (await rig.Service.LinksAsync(id, Rig.Alice, rig.Ct)).Select(l => l.Link.Ref).Order());
        Assert.Equal(TicketError.InvalidInput, (await rig.Service.AddLinkAsync(id, TicketLinkKind.Blob, "", Rig.Alice, rig.Ct)).Error);
        Assert.Equal(TicketError.InvalidInput, (await rig.Service.AddLinkAsync(id, (TicketLinkKind)99, "x", Rig.Alice, rig.Ct)).Error);
    }

    [Fact]
    public async Task A_reason_naming_a_visible_ticket_resolves_and_any_other_id_resolves_to_nothing_and_refuses_nothing()
    {
        var rig = new Rig();
        var carols = await rig.OpenAsync(Rig.Carol, "Need repo access");
        var daves = await rig.OpenAsync(Rig.Dave, "Dave's private problem");
        var reason = $"Granting per {carols.Id.Value.ToLowerInvariant()} and {daves.Id.Value} and TKT-AAAAAAAAAAAA.";

        var asCarol = await rig.Reasons.ResolveReasonAsync(reason, Rig.Carol, rig.Ct);
        var asOwner = await rig.Reasons.ResolveReasonAsync(reason, Rig.Owner, rig.Ct);
        var none = await rig.Reasons.ResolveReasonAsync("no ticket mentioned here", Rig.Carol, rig.Ct);

        var carol = Assert.Single(asCarol);
        Assert.Equal(carols.Id, carol.Id);
        Assert.Equal("Need repo access", carol.Subject);
        Assert.Equal(2, asOwner.Count);
        Assert.Empty(none);
        Assert.Equal(3, rig.Counters.Get(SupportCounters.ReasonRefsResolved));
        Assert.Equal(3, rig.Counters.Get(SupportCounters.ReasonRefsUnresolvable));
        Assert.Equal(2, rig.Log.Entries.Count(e => e.Kind == SupportAuditKinds.ReasonResolve));
    }

    [Fact]
    public async Task A_ticket_can_be_created_from_a_reason()
    {
        var rig = new Rig();

        var result = await rig.Reasons.CreateFromReasonAsync(new NewTicket(TicketCategory.AccessRequest, "Grant read access", "Reason: needs the repo."), Rig.Charles, rig.Ct);

        Assert.True(result.Succeeded);
        Assert.True(result.Ticket!.AgentOrigin);
    }

    [Fact]
    public async Task A_resolved_ticket_with_no_activity_closes_after_the_configured_days_as_the_autoclose_principal()
    {
        var rig = new Rig();
        var ticket = await rig.ResolveAsync(await rig.OpenAsync(Rig.Carol));
        rig.Clock.Advance(TimeSpan.FromDays(13));

        Assert.Equal(0, await rig.Sweep.RunAsync(rig.Ct));
        rig.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(1, await rig.Sweep.RunAsync(rig.Ct));

        var after = (await rig.Service.GetAsync(ticket.Id, Rig.Alice, rig.Ct)).Ticket!;
        Assert.Equal(TicketStatus.Closed, after.Status);
        Assert.Contains(rig.Log.Entries, e => e.Kind == SupportAuditKinds.AutoClose && e.Actor == "system:support-autoclose");
        Assert.Equal(1, rig.Counters.Get(SupportCounters.AutoClosed));
        Assert.Contains(rig.Sink.Events, e => e.Kind == SupportEventKind.AutoClosed && e.Actor.Equals(TicketService.AutoClosePrincipal));
        Assert.NotNull(rig.SweepState.LastSweepAt);
    }

    [Fact]
    public async Task Only_resolved_tickets_auto_close()
    {
        var rig = new Rig();
        var open = await rig.OpenAsync(Rig.Carol, "open");
        var working = await rig.OpenAsync(Rig.Dave, "working");
        await rig.Service.ChangeStatusAsync(working.Id, TicketStatus.InProgress, Rig.Alice, rig.Ct);
        rig.Clock.Advance(TimeSpan.FromDays(60));

        Assert.Equal(0, await rig.Sweep.RunAsync(rig.Ct));

        Assert.Equal(TicketStatus.Open, (await rig.Service.GetAsync(open.Id, Rig.Alice, rig.Ct)).Ticket!.Status);
        Assert.Equal(TicketStatus.InProgress, (await rig.Service.GetAsync(working.Id, Rig.Alice, rig.Ct)).Ticket!.Status);
    }

    [Fact]
    public async Task A_reply_restarts_the_window()
    {
        var rig = new Rig();
        var ticket = await rig.ResolveAsync(await rig.OpenAsync(Rig.Carol));
        rig.Clock.Advance(TimeSpan.FromDays(10));
        await rig.Service.PostAsync(ticket.Id, new NewMessage("Anything else?"), Rig.Alice, rig.Ct);
        rig.Clock.Advance(TimeSpan.FromDays(10));

        Assert.Equal(0, await rig.Sweep.RunAsync(rig.Ct));
        rig.Clock.Advance(TimeSpan.FromDays(4));
        Assert.Equal(1, await rig.Sweep.RunAsync(rig.Ct));
    }

    [Fact]
    public async Task The_window_follows_the_setting()
    {
        var rig = new Rig();
        rig.Options.Current = new SupportOptions { AutoCloseDays = 3 };
        await rig.ResolveAsync(await rig.OpenAsync(Rig.Carol));
        rig.Clock.Advance(TimeSpan.FromDays(3));

        Assert.Equal(1, await rig.Sweep.RunAsync(rig.Ct));
    }

    [Fact]
    public async Task A_failing_audit_stops_the_sweep_without_closing_anything()
    {
        var rig = new Rig();
        var ticket = await rig.ResolveAsync(await rig.OpenAsync(Rig.Carol));
        rig.Clock.Advance(TimeSpan.FromDays(20));
        rig.Log.Fail = true;

        var service = new AutoCloseSweepService(rig.Sweep, rig.Clock);
        await service.TickAsync(rig.Ct);

        rig.Log.Fail = false;
        Assert.Equal(TicketStatus.Resolved, (await rig.Service.GetAsync(ticket.Id, Rig.Alice, rig.Ct)).Ticket!.Status);
        Assert.Null(rig.SweepState.LastSweepAt);
    }
}
