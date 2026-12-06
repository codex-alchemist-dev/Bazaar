using System.Net;
using Bazaar.Contracts.IssueFiler;
using Cdax.Core;

namespace Bazaar.Server.IssueFiler.Http.Tests;

public class IssueFilerRouteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Listing_shows_only_pending_holds_with_the_exact_redacted_draft()
    {
        await using var rig = await Rig.CreateAsync();
        var pending = rig.AddHold("fp1");
        var decided = rig.AddHold("fp2");
        var expired = rig.AddHold("fp3", expires: Rig.Now.AddMinutes(-1));
        rig.Holds.Decided[decided.HoldId] = (Rig.Alice, HoldDecision.Rejected);

        var response = await rig.SendAsync(HttpMethod.Get, IssueFilerRoutes.Holds, "owner");
        var reply = await Rig.ReplyAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(IssueFilerOutcomes.Ok, reply.Outcome);
        var one = Assert.Single(reply.Holds!);
        Assert.Equal(pending.HoldId, one.HoldId);
        Assert.Equal(pending.RenderedTitle, one.Title);
        Assert.Equal(pending.RenderedBody, one.Body);
        Assert.Equal(["bazaar-auto"], one.Labels);
        Assert.Equal("kodo.incident", one.SignalKind);
        Assert.Equal("install", one.ScopeKind);
        Assert.Equal("self", one.ScopeId);
        Assert.Equal(pending.CreatedAt, one.CreatedAt);
        Assert.DoesNotContain(reply.Holds!, h => h.HoldId == expired.HoldId);
    }

    [Fact]
    public async Task Listing_never_files_or_decides_anything()
    {
        await using var rig = await Rig.CreateAsync();
        rig.AddHold("fp1");

        await rig.SendAsync(HttpMethod.Get, IssueFilerRoutes.Holds, "alice");

        Assert.Empty(rig.Sink.Calls);
        Assert.Empty(rig.Holds.Decided);
        Assert.Empty(rig.Ledger.Rows);
    }

    [Fact]
    public async Task Approve_files_the_stored_draft_and_decides_the_hold()
    {
        await using var rig = await Rig.CreateAsync();
        var hold = rig.AddHold("fp1");

        var response = await rig.SendAsync(HttpMethod.Post, IssueFilerRoutes.Approve(hold.HoldId), "alice");
        var reply = await Rig.ReplyAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(IssueFilerOutcomes.Filed, reply.Outcome);
        Assert.Equal(["find", "create"], rig.Sink.Calls);
        Assert.Equal(hold.RenderedTitle, rig.Sink.LastTitle);
        Assert.Equal(HoldDecision.Approved, rig.Holds.Decided[hold.HoldId].Decision);
        Assert.Equal(Rig.Alice, rig.Holds.Decided[hold.HoldId].By);
        Assert.Contains(rig.Ledger.Rows, r => r.Event == LedgerEvents.Filed);
    }

    [Fact]
    public async Task Reject_rejects_the_hold_and_sends_nothing()
    {
        await using var rig = await Rig.CreateAsync();
        var hold = rig.AddHold("fp1");

        var response = await rig.SendAsync(HttpMethod.Post, IssueFilerRoutes.Reject(hold.HoldId), "owner");
        var reply = await Rig.ReplyAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(IssueFilerOutcomes.Rejected, reply.Outcome);
        Assert.Empty(rig.Sink.Calls);
        Assert.Equal(HoldDecision.Rejected, rig.Holds.Decided[hold.HoldId].Decision);
    }

    [Fact]
    public async Task An_agent_is_denied_on_every_route_and_nothing_happens()
    {
        await using var rig = await Rig.CreateAsync();
        var hold = rig.AddHold("fp1");

        var list = await rig.SendAsync(HttpMethod.Get, IssueFilerRoutes.Holds, "agent");
        var approve = await rig.SendAsync(HttpMethod.Post, IssueFilerRoutes.Approve(hold.HoldId), "agent");
        var reject = await rig.SendAsync(HttpMethod.Post, IssueFilerRoutes.Reject(hold.HoldId), "agent");

        foreach (var response in new[] { list, approve, reject })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var reply = await Rig.ReplyAsync(response);
            Assert.Equal(IssueFilerOutcomes.Denied, reply.Outcome);
            Assert.Null(reply.Holds);
        }

        Assert.Empty(rig.Sink.Calls);
        Assert.Empty(rig.Holds.Decided);
        Assert.Empty(rig.Ledger.Rows);
    }

    [Fact]
    public async Task An_unauthenticated_caller_gets_401_and_nothing_happens()
    {
        await using var rig = await Rig.CreateAsync();
        var hold = rig.AddHold("fp1");

        var response = await rig.SendAsync(HttpMethod.Post, IssueFilerRoutes.Approve(hold.HoldId), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(rig.Holds.Decided);
    }

    [Fact]
    public async Task An_unknown_or_already_decided_hold_is_not_found()
    {
        await using var rig = await Rig.CreateAsync();
        var hold = rig.AddHold("fp1");
        rig.Holds.Decided[hold.HoldId] = (Rig.Alice, HoldDecision.Rejected);

        var unknown = await rig.SendAsync(HttpMethod.Post, IssueFilerRoutes.Approve(Guid.NewGuid()), "owner");
        var again = await rig.SendAsync(HttpMethod.Post, IssueFilerRoutes.Reject(hold.HoldId), "owner");

        foreach (var response in new[] { unknown, again })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(IssueFilerOutcomes.NotFound, (await Rig.ReplyAsync(response)).Outcome);
        }

        Assert.Empty(rig.Sink.Calls);
    }

    [Fact]
    public async Task A_body_cannot_override_the_actor()
    {
        await using var rig = await Rig.CreateAsync();
        var hold = rig.AddHold("fp1");

        var response = await rig.SendAsync(
            HttpMethod.Post, IssueFilerRoutes.Reject(hold.HoldId), "alice",
            """{"actor":"user:owner","decidedBy":"user:owner","onBehalfOf":"user:owner"}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Principal.User(Rig.AliceId.ToString("N")), rig.Holds.Decided[hold.HoldId].By);
        Assert.Contains(rig.Ledger.Rows, r => r.Actor == Principal.User(Rig.AliceId.ToString("N")));
        Assert.DoesNotContain(rig.Ledger.Rows, r => r.Actor == Principal.User("owner"));
    }

    [Fact]
    public async Task A_filing_that_fails_keeps_the_hold_pending_and_says_so()
    {
        await using var rig = await Rig.CreateAsync();
        rig.Options.Destination = string.Empty;
        var hold = rig.AddHold("fp1");

        var response = await rig.SendAsync(HttpMethod.Post, IssueFilerRoutes.Approve(hold.HoldId), "owner");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(IssueFilerOutcomes.Failed, (await Rig.ReplyAsync(response)).Outcome);
        Assert.Empty(rig.Holds.Decided);
    }

    [Fact]
    public async Task A_missing_service_answers_503_on_every_route()
    {
        await using var rig = await Rig.CreateAsync(withService: false);
        var id = Guid.NewGuid();

        var list = await rig.SendAsync(HttpMethod.Get, IssueFilerRoutes.Holds, "owner");
        var approve = await rig.SendAsync(HttpMethod.Post, IssueFilerRoutes.Approve(id), "owner");
        var reject = await rig.SendAsync(HttpMethod.Post, IssueFilerRoutes.Reject(id), "owner");

        foreach (var response in new[] { list, approve, reject })
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(IssueFilerOutcomes.Unavailable, (await Rig.ReplyAsync(response)).Outcome);
        }
    }

    [Fact]
    public void The_component_is_an_off_by_default_adapter_of_the_issue_filer()
    {
        var manifest = IssueFilerHttpComponent.ManifestDefinition;

        Assert.Equal("issue-filer-http", manifest.Id);
        Assert.Equal(ComponentKind.Adapter, manifest.Kind);
        Assert.Equal(["issue-filer"], manifest.DependsOn);
        Assert.False(manifest.EnabledByDefault);
    }
}
