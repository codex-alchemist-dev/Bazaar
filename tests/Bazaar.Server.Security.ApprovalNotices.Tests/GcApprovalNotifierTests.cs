using System.Collections.Immutable;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.GcPing;
using Bazaar.Server.Security.Approvals;

namespace Bazaar.Server.Security.ApprovalNotices.Tests;

public sealed class GcApprovalNotifierTests
{
    private static readonly Guid _gc = Guid.NewGuid();
    private static readonly Guid _agent = Guid.NewGuid();
    private static readonly Guid _owner = Guid.NewGuid();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Agent(AgentPingStatus status = AgentPingStatus.Posted) : IAgentPinger
    {
        public readonly List<(Guid Agent, Guid Gc, IReadOnlyList<Guid> To, string Text, IReadOnlyList<AgentPostRef> Refs)> Posts = [];

        public Task<AgentPingOutcome> CheckAsync(Guid agentId, Guid gcId, IReadOnlyList<Guid> toAgentIds, CancellationToken ct) => Task.FromResult(new AgentPingOutcome(status));

        public Task<AgentPingOutcome> PostAsync(Guid agentId, Guid turnId, Guid gcId, IReadOnlyList<Guid> toAgentIds, string text, IReadOnlyList<AgentPostRef> refs, AgentPostOrigin origin, int maxMessageBytes, CancellationToken ct)
        {
            Posts.Add((agentId, gcId, toAgentIds, text, refs));
            return Task.FromResult(new AgentPingOutcome(status, 7));
        }
    }

    private sealed class System : IGcPinger
    {
        public readonly List<(Guid Gc, Guid SealAs, string Key, IReadOnlyList<PingPart> Parts)> Posts = [];

        public Task<GcMentionRoster> MembersAsync(Guid gcId, CancellationToken ct) => Task.FromResult(new GcMentionRoster(_owner, []));

        public Task<PingResult> PostAsync(Guid gcId, Guid sealAsAgentId, string key, IReadOnlyList<PingPart> parts, CancellationToken ct)
        {
            Posts.Add((gcId, sealAsAgentId, key, parts));
            return Task.FromResult(new PingResult(true, false, 9, [], []));
        }

        public Task<bool> JoinAsync(Guid gcId, Guid principalId, string key, CancellationToken ct) => Task.FromResult(true);
    }

    private static ApprovalRequest Request(Guid? gc = null) => new(
        Guid.NewGuid(), _agent.ToString("D"), Guid.NewGuid(), "repo.push", null, new byte[32], "{}", ImmutableArray<Bazaar.Server.Security.Taint.TaintSource>.Empty,
        ApprovalStatus.Pending, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), GcId: gc, Note: "OwnerApprovalRequired");

    [Fact]
    public async Task A_filed_request_is_said_by_the_agent_to_the_owner_with_the_approval_attached()
    {
        var agent = new Agent();
        var request = Request(_gc);
        await new GcApprovalNotifier(agent, new System()).FiledAsync(request, Guid.NewGuid(), Ct);

        var post = Assert.Single(agent.Posts);
        Assert.Equal((_agent, _gc), (post.Agent, post.Gc));
        Assert.Equal([_owner], post.To);
        Assert.Contains("approval needed: repo.push - OwnerApprovalRequired", post.Text, StringComparison.Ordinal);
        var attached = Assert.Single(post.Refs);
        Assert.Equal(("approval", request.Id.ToString("D")), (attached.Kind, attached.Id));
        Assert.Contains("repo.push", attached.SnapshotJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_the_agent_cannot_ping_the_owner_the_system_says_it_and_mentions_the_owner()
    {
        var system = new System();
        await new GcApprovalNotifier(new Agent(AgentPingStatus.TargetNotAMember), system).FiledAsync(Request(_gc), null, Ct);

        var post = Assert.Single(system.Posts);
        Assert.Contains(post.Parts, p => p is MentionPart m && m.PrincipalId == _owner);
        Assert.Contains(post.Parts, p => p is TextPart t && t.Value.Contains("approval needed: repo.push", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ApprovalOutcomeKind.Approved, "approved")]
    [InlineData(ApprovalOutcomeKind.Denied, "denied")]
    [InlineData(ApprovalOutcomeKind.Revoked, "revoked")]
    public async Task A_decision_is_said_by_the_system_and_mentions_the_agent(ApprovalOutcomeKind kind, string verb)
    {
        var system = new System();
        var request = Request(_gc);
        await new GcApprovalNotifier(new Agent(), system).DecidedAsync(request, kind, Ct);

        var post = Assert.Single(system.Posts);
        Assert.Equal(_gc, post.Gc);
        Assert.Equal($"approval:{verb}:{request.Id:D}", post.Key);
        Assert.Contains(post.Parts, p => p is MentionPart m && m.PrincipalId == _agent);
        Assert.Contains(post.Parts, p => p is TextPart t && t.Value.Contains($"the owner {verb} repo.push", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_request_with_no_chat_posts_nothing()
    {
        var agent = new Agent();
        var system = new System();
        var notifier = new GcApprovalNotifier(agent, system);
        await notifier.FiledAsync(Request(), null, Ct);
        await notifier.DecidedAsync(Request(), ApprovalOutcomeKind.Approved, Ct);

        Assert.Empty(agent.Posts);
        Assert.Empty(system.Posts);
    }
}
