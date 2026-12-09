using System.Text.Json.Nodes;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.Tests.Agents.Turns;

/// <summary>Typed policy denials (doc 17) and the permission snapshot context source. No database and no dispatcher.</summary>
public sealed class PermissionSnapshotAndDenialTests
{
    private static TurnContextRequest Request(Guid agentId) =>
        new(agentId, Guid.CreateVersion7(), TurnRole.Actor, "wake", []);

    /// <summary>A snapshot source whose answer the test sets, and which counts its reads.</summary>
    private sealed class FakeSnapshotSource(params PermissionSnapshot?[] answers) : IPermissionSnapshotSource
    {
        private int _next;
        public int Reads { get; private set; }

        public Task<PermissionSnapshot?> ReadAsync(Guid agentId, CancellationToken cancellationToken)
        {
            Reads++;
            var answer = answers[Math.Min(_next, answers.Length - 1)];
            _next++;
            return Task.FromResult(answer);
        }
    }

    [Theory]
    [InlineData(PolicyReason.HardTaintTier2, PolicyOutcome.RequireApproval, "owner_approval", true)]
    [InlineData(PolicyReason.OwnerApprovalRequired, PolicyOutcome.RequireApproval, "owner_approval", true)]
    [InlineData(PolicyReason.HumanPerformsAction, PolicyOutcome.Deny, "human", false)]
    [InlineData(PolicyReason.TierDenied, PolicyOutcome.Deny, null, false)]
    [InlineData(PolicyReason.RoleNotPermitted, PolicyOutcome.Deny, null, false)]
    [InlineData(PolicyReason.RateLimited, PolicyOutcome.Deny, null, false)]
    public void A_policy_refusal_names_its_reason_and_whether_approval_can_be_requested(
        PolicyReason reason, PolicyOutcome outcome, string? neededTier, bool canRequest)
    {
        var denial = ToolDenialMapper.ForPolicy(outcome, reason);

        Assert.Equal(reason.ToString(), denial.Reason);
        Assert.Equal(neededTier, denial.NeededTier);
        Assert.Equal(canRequest, denial.CanRequestApproval);
    }

    [Fact]
    public void A_dispatcher_refusal_is_never_approvable()
    {
        var denial = ToolDenialMapper.ForDispatcher("unknown tool");

        Assert.Equal("unknown tool", denial.Reason);
        Assert.Null(denial.NeededTier);
        Assert.False(denial.CanRequestApproval);
    }

    [Fact]
    public void A_denied_call_reaches_the_model_as_a_typed_object()
    {
        var denial = new ToolDenial("HardTaintTier2", "owner_approval", CanRequestApproval: true);

        var json = JsonNode.Parse(ToolStepPlanner.ResultText(ToolDispatchOutcome.Denied, null, "HardTaintTier2", denial))!.AsObject();

        Assert.Equal("denied", json["status"]!.GetValue<string>());
        Assert.Equal("HardTaintTier2", json["reason"]!.GetValue<string>());
        Assert.Equal("owner_approval", json["needed_tier"]!.GetValue<string>());
        Assert.True(json["can_request_approval"]!.GetValue<bool>());
        Assert.Equal(4, json.Count);
    }

    [Fact]
    public void A_held_call_is_typed_as_pending_approval()
    {
        var denial = new ToolDenial("OwnerApprovalRequired", "owner_approval", CanRequestApproval: true);

        var json = JsonNode.Parse(ToolStepPlanner.ResultText(ToolDispatchOutcome.PendingApproval, null, null, denial))!.AsObject();

        Assert.Equal("pending_approval", json["status"]!.GetValue<string>());
    }

    [Fact]
    public void A_refusal_without_a_typed_denial_keeps_the_plain_text()
    {
        Assert.Equal("The tool call was denied by policy and did not run: RequiresGrant", ToolStepPlanner.ResultText(ToolDispatchOutcome.Denied, null, "RequiresGrant"));
    }

    [Fact]
    public async Task The_snapshot_is_appended_once_and_again_only_when_it_changes()
    {
        var agent = Guid.CreateVersion7();
        var source = new FakeSnapshotSource(new PermissionSnapshot(TaintState.Clean), new PermissionSnapshot(TaintState.Clean), new PermissionSnapshot(TaintState.Hard));
        var context = new PermissionSnapshotContextSource(source);

        var first = await context.ReadAsync(Request(agent), CancellationToken.None);
        var unchanged = await context.ReadAsync(Request(agent), CancellationToken.None);
        var changed = await context.ReadAsync(Request(agent), CancellationToken.None);

        Assert.Single(first);
        Assert.Equal(ContextSection.PermissionSnapshot, first[0].Section);
        Assert.Contains("taint clean", first[0].Text);
        Assert.Empty(unchanged);
        Assert.Single(changed);
        Assert.Contains("taint hard", changed[0].Text);
    }

    [Fact]
    public async Task Each_agent_has_its_own_last_shown_snapshot()
    {
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var source = new FakeSnapshotSource(new PermissionSnapshot(TaintState.Soft));
        var context = new PermissionSnapshotContextSource(source);

        Assert.Single(await context.ReadAsync(Request(first), CancellationToken.None));
        Assert.Single(await context.ReadAsync(Request(second), CancellationToken.None));
    }

    [Fact]
    public async Task Without_a_source_or_a_snapshot_nothing_is_appended()
    {
        var agent = Guid.CreateVersion7();

        Assert.Empty(await new PermissionSnapshotContextSource(null).ReadAsync(Request(agent), CancellationToken.None));
        Assert.Empty(await new PermissionSnapshotContextSource(new FakeSnapshotSource([null])).ReadAsync(Request(agent), CancellationToken.None));
    }

    [Fact]
    public void The_rendered_snapshot_lists_withheld_tools_and_live_approvals_by_name_and_expiry()
    {
        var text = PermissionSnapshotContextSource.Render(new PermissionSnapshot(
            TaintState.Clean,
            ["fs.read", "git.push"],
            [new Bazaar.Server.Security.Approvals.GrantedApproval("mail.send", new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero))]));

        Assert.Contains("Withheld tools: fs.read, git.push.", text);
        Assert.Contains("Approved and not yet used: mail.send until 2026-12-10T00:00:00.0000000+00:00.", text);
    }

    [Fact]
    public void An_empty_snapshot_says_none_for_both_parts()
    {
        var text = PermissionSnapshotContextSource.Render(new PermissionSnapshot(TaintState.Clean));

        Assert.Contains("Withheld tools: none.", text);
        Assert.Contains("Approved and not yet used: none.", text);
    }

    [Fact]
    public void The_snapshot_text_names_only_the_taint_level()
    {
        var text = PermissionSnapshotContextSource.Render(new PermissionSnapshot(TaintState.Hard));

        Assert.Contains("information only, it grants nothing", text);
        Assert.DoesNotContain("taint_sources", text);
    }
}
