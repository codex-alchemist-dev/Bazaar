using System.Net;
using Bazaar.Contracts.Reimport;
using Cdax.Core;
using Cdax.Core.Hosting;

namespace Bazaar.Server.Reimport.Http.Tests;

/// <summary>The re-import routes over the real service (docs/design/76 sections 6.7 and 7): authorisation, denial and the happy paths.</summary>
public sealed class ReimportRouteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DecideRequestDto Take(ReimportConflictDto c) => new("take_theirs", null, c.Ours);

    [Fact]
    public void The_manifest_is_an_optional_adapter_over_reimport()
    {
        var manifest = ReimportHttpComponent.ManifestDefinition;
        Assert.Equal("reimport-http", manifest.Id);
        Assert.Equal(ComponentKind.Adapter, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["reimport"], manifest.DependsOn);
    }

    [Fact]
    public async Task An_anonymous_caller_is_unauthorised_and_an_agent_is_denied_on_every_route()
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync();
        var conflict = session.Conflicts[0];
        var paths = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Get, ReimportRoutes.Sessions, null),
            (HttpMethod.Get, ReimportRoutes.Session(session.SessionId), null),
            (HttpMethod.Post, ReimportRoutes.Decide(session.SessionId, conflict.ConflictId), new DecideRequestDto("keep_ours", null, conflict.Ours)),
            (HttpMethod.Post, ReimportRoutes.DecideGroup(session.SessionId), new GroupDecideRequestDto("g", "g", "keep_ours", [])),
            (HttpMethod.Post, ReimportRoutes.Commit(session.SessionId), null),
        };

        foreach (var (method, path, body) in paths)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await rig.SendAsync(method, path, null, body)).StatusCode);
            var denied = await rig.SendAsync(method, path, "agent", body);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal(ReimportOutcomes.Denied, (await Rig.ReplyAsync(denied)).Outcome);
        }

        Assert.Empty(rig.Target.Writes);
    }

    [Fact]
    public async Task A_member_lists_only_their_own_open_sessions()
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync();

        var mine = await Rig.ReplyAsync(await rig.SendAsync(HttpMethod.Get, ReimportRoutes.Sessions, "alice"));
        var info = Assert.Single(mine.Sessions!);
        Assert.Equal(session.SessionId, info.SessionId);
        Assert.Equal("awaiting_review", info.State);
        Assert.Equal((2, 2), (info.ConflictsTotal, info.ConflictsOpen));
        Assert.StartsWith("Re-import sha256-a", info.Label, StringComparison.Ordinal);

        Assert.Empty((await Rig.ReplyAsync(await rig.SendAsync(HttpMethod.Get, ReimportRoutes.Sessions, "bob"))).Sessions!);
    }

    [Fact]
    public async Task A_session_is_visible_to_its_submitter_and_the_owner_and_does_not_exist_for_anyone_else()
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync();
        var path = ReimportRoutes.Session(session.SessionId);

        var view = (await Rig.ReplyAsync(await rig.SendAsync(HttpMethod.Get, path, "alice"))).View!;
        Assert.Equal(2, view.Conflicts.Count);
        Assert.All(view.Conflicts, c => Assert.Equal("open", c.State));
        Assert.Equal(HttpStatusCode.OK, (await rig.SendAsync(HttpMethod.Get, path, "owner")).StatusCode);

        var other = await rig.SendAsync(HttpMethod.Get, path, "bob");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(ReimportOutcomes.NotFound, (await Rig.ReplyAsync(other)).Outcome);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.SendAsync(HttpMethod.Get, ReimportRoutes.Session(Guid.NewGuid()), "alice")).StatusCode);
    }

    [Fact]
    public async Task A_decision_writes_through_the_target_as_the_caller_and_is_audited()
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync();
        var conflict = (await Rig.ReplyAsync(await rig.SendAsync(HttpMethod.Get, ReimportRoutes.Session(session.SessionId), "alice"))).View!.Conflicts
            .First(c => c.TargetId == "t1");

        var response = await rig.SendAsync(HttpMethod.Post, ReimportRoutes.Decide(session.SessionId, conflict.ConflictId), "alice", Take(conflict));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reply = await Rig.ReplyAsync(response);
        Assert.Equal(ReimportOutcomes.Ok, reply.Outcome);
        Assert.Equal(1, reply.View!.Session.ConflictsOpen);
        Assert.Equal("resolved", reply.View.Conflicts.First(c => c.TargetId == "t1").State);
        Assert.Equal("Theirs-t1", rig.Target.Objects["t1"]["title"]);
        var write = Assert.Single(rig.Target.Writes);
        Assert.Equal(Rig.Alice, write.Actor);
        Assert.Equal("reimport:" + session.SessionId.ToString("D"), write.Via);
        var audit = Assert.Single(rig.Audit.Entries, e => e.Kind == ReimportAuditKinds.ConflictDecided);
        Assert.Equal(Rig.Alice.ToString(), audit.Actor);
    }

    [Fact]
    public async Task A_decision_by_another_member_finds_no_conflict_and_writes_nothing()
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync();
        var conflict = session.Conflicts[0];

        var response = await rig.SendAsync(
            HttpMethod.Post, ReimportRoutes.Decide(session.SessionId, conflict.ConflictId), "bob", new DecideRequestDto("take_theirs", null, conflict.Ours));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(rig.Target.Writes);
    }

    [Fact]
    public async Task A_decision_against_an_ours_the_person_did_not_see_answers_stale_with_the_session_and_writes_nothing()
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync();
        var conflict = session.Conflicts[0];

        var response = await rig.SendAsync(
            HttpMethod.Post, ReimportRoutes.Decide(session.SessionId, conflict.ConflictId), "alice", new DecideRequestDto("take_theirs", null, "something-else"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var reply = await Rig.ReplyAsync(response);
        Assert.Equal(ReimportOutcomes.Stale, reply.Outcome);
        Assert.Equal(2, reply.View!.Session.ConflictsOpen);
        Assert.Empty(rig.Target.Writes);
    }

    [Fact]
    public async Task Ours_changing_after_the_diff_marks_the_conflict_stale_and_the_next_decision_sees_the_new_ours()
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync();
        var conflict = session.Conflicts.First(c => c.TargetId == "t1");
        rig.Target.Objects["t1"]["title"] = "Edited-meanwhile";

        var stale = await rig.SendAsync(HttpMethod.Post, ReimportRoutes.Decide(session.SessionId, conflict.ConflictId), "alice", Take(new ReimportConflictDto(conflict.ConflictId, "task", "t1", "title", null, conflict.Ours, null, null, "open", null, null)));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var reply = await Rig.ReplyAsync(stale);
        Assert.Equal(ReimportOutcomes.Stale, reply.Outcome);
        var fresh = reply.View!.Conflicts.First(c => c.ConflictId == conflict.ConflictId);
        Assert.Equal(("stale", "Edited-meanwhile"), (fresh.State, fresh.Ours));
        Assert.Empty(rig.Target.Writes);

        var again = await rig.SendAsync(HttpMethod.Post, ReimportRoutes.Decide(session.SessionId, conflict.ConflictId), "alice", Take(fresh));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("Theirs-t1", rig.Target.Objects["t1"]["title"]);
    }

    [Theory]
    [InlineData("accept_all")]
    [InlineData("")]
    public async Task An_unknown_choice_is_refused_as_data(string choice)
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync();
        var conflict = session.Conflicts[0];

        var response = await rig.SendAsync(
            HttpMethod.Post, ReimportRoutes.Decide(session.SessionId, conflict.ConflictId), "alice", new DecideRequestDto(choice, null, conflict.Ours));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ReimportOutcomes.Refused, (await Rig.ReplyAsync(response)).Outcome);
        Assert.Empty(rig.Target.Writes);
    }

    [Fact]
    public async Task A_manual_choice_without_a_value_is_refused_and_a_second_decision_on_the_same_conflict_is_refused()
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync();
        var conflict = session.Conflicts.First(c => c.TargetId == "t1");
        var path = ReimportRoutes.Decide(session.SessionId, conflict.ConflictId);

        var manual = await rig.SendAsync(HttpMethod.Post, path, "alice", new DecideRequestDto("manual_value", null, conflict.Ours));
        Assert.Equal(HttpStatusCode.BadRequest, manual.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await rig.SendAsync(HttpMethod.Post, path, "alice", new DecideRequestDto("keep_ours", null, conflict.Ours))).StatusCode);
        var twice = await rig.SendAsync(HttpMethod.Post, path, "alice", new DecideRequestDto("keep_ours", null, conflict.Ours));
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        var reply = await Rig.ReplyAsync(twice);
        Assert.Equal((ReimportOutcomes.Refused, "already_decided"), (reply.Outcome, reply.Detail));
    }

    [Fact]
    public async Task A_decision_on_behalf_of_another_member_is_denied_when_the_authoriser_refuses()
    {
        await using var rig = await Rig.CreateAsync(allowOnBehalf: false);
        var session = await rig.SubmitConflictsAsync();
        var conflict = session.Conflicts[0];

        var response = await rig.SendAsync(
            HttpMethod.Post, ReimportRoutes.Decide(session.SessionId, conflict.ConflictId), "alice",
            new DecideRequestDto("take_theirs", null, conflict.Ours, "user:someone-else"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ReimportOutcomes.Denied, (await Rig.ReplyAsync(response)).Outcome);
        Assert.Empty(rig.Target.Writes);
    }

    [Fact]
    public async Task Commit_is_refused_while_any_conflict_is_undecided_and_succeeds_once_all_are_decided()
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync();
        var commit = ReimportRoutes.Commit(session.SessionId);

        var refused = await rig.SendAsync(HttpMethod.Post, commit, "alice");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var reply = await Rig.ReplyAsync(refused);
        Assert.Equal((ReimportOutcomes.Refused, "conflicts_undecided"), (reply.Outcome, reply.Detail));
        Assert.Equal("awaiting_review", reply.View!.Session.State);

        foreach (var conflict in session.Conflicts)
        {
            var decide = await rig.SendAsync(HttpMethod.Post, ReimportRoutes.Decide(session.SessionId, conflict.ConflictId), "alice", new DecideRequestDto("keep_ours", null, conflict.Ours));
            Assert.Equal(HttpStatusCode.OK, decide.StatusCode);
        }

        var done = await rig.SendAsync(HttpMethod.Post, commit, "alice");
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal("complete", (await Rig.ReplyAsync(done)).View!.Session.State);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.SendAsync(HttpMethod.Post, commit, "bob")).StatusCode);
    }

    [Fact]
    public async Task A_group_decision_needs_the_exact_reviewed_set_and_one_matching_confirmation()
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync();
        var ids = session.Conflicts.Select(c => c.ConflictId).ToList();
        var path = ReimportRoutes.DecideGroup(session.SessionId);

        // A partial reviewed set, a different confirmation key and an empty group are all refused with nothing written.
        var partial = await rig.SendAsync(HttpMethod.Post, path, "alice", new GroupDecideRequestDto("g", "g", "take_theirs", [ids[0]]));
        Assert.Equal((HttpStatusCode.Conflict, "group_not_confirmed"), (partial.StatusCode, (await Rig.ReplyAsync(partial)).Detail));
        var wrongKey = await rig.SendAsync(HttpMethod.Post, path, "alice", new GroupDecideRequestDto("g", "other", "take_theirs", ids));
        Assert.Equal(ReimportOutcomes.Refused, (await Rig.ReplyAsync(wrongKey)).Outcome);
        var unknown = await rig.SendAsync(HttpMethod.Post, path, "alice", new GroupDecideRequestDto("nope", "nope", "take_theirs", []));
        Assert.Equal(HttpStatusCode.Conflict, unknown.StatusCode);
        Assert.Empty(rig.Target.Writes);

        var ok = await rig.SendAsync(HttpMethod.Post, path, "alice", new GroupDecideRequestDto("g", "g", "take_theirs", ids));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var view = (await Rig.ReplyAsync(ok)).View!;
        Assert.Equal(0, view.Session.ConflictsOpen);
        Assert.Equal(2, rig.Target.Writes.Count);
        Assert.All(rig.Target.Writes, w => Assert.Equal(Rig.Alice, w.Actor));
        Assert.Equal(HttpStatusCode.NotFound, (await rig.SendAsync(HttpMethod.Post, path, "bob", new GroupDecideRequestDto("g", "g", "take_theirs", ids))).StatusCode);
    }

    [Fact]
    public async Task A_group_decision_leaves_conflicts_of_other_groups_alone()
    {
        await using var rig = await Rig.CreateAsync();
        var session = await rig.SubmitConflictsAsync(secondGroup: "h");
        var inG = session.Conflicts.Single(c => c.GroupKey == "g").ConflictId;

        var response = await rig.SendAsync(HttpMethod.Post, ReimportRoutes.DecideGroup(session.SessionId), "alice", new GroupDecideRequestDto("g", "g", "keep_ours", [inG]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, (await Rig.ReplyAsync(response)).View!.Session.ConflictsOpen);
    }

    [Fact]
    public async Task Without_the_re_import_service_every_route_answers_unavailable()
    {
        await using var rig = await Rig.CreateAsync(withService: false);
        var session = Guid.NewGuid();

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, ReimportRoutes.Sessions),
            (HttpMethod.Get, ReimportRoutes.Session(session)),
            (HttpMethod.Post, ReimportRoutes.Commit(session)),
        })
        {
            var response = await rig.SendAsync(method, path, "alice");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(ReimportOutcomes.Unavailable, (await Rig.ReplyAsync(response)).Outcome);
        }
    }
}
