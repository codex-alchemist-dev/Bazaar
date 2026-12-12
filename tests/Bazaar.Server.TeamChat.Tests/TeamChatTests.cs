using System.Text.Json;
using Bazaar.RyuseiFuda.Intake;
using Bazaar.RyuseiFuda.Roadmap;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.GcPing;
using Bazaar.Server.Setup.FirstRun;

namespace Bazaar.Server.TeamChat.Tests;

public sealed class TeamChatTests
{
    private static readonly Guid _me = Guid.NewGuid();
    private static readonly Guid _dana = Guid.NewGuid();
    private static readonly Guid _lee = Guid.NewGuid();
    private static readonly Guid _gc = Guid.NewGuid();

    private sealed class FakeSink : IAgentRefPostSink
    {
        public List<(string Gc, string Text, IReadOnlyList<AgentPostRef> Refs)> Posts { get; } = [];

        public bool Refuse { get; set; }

        public Task PostAsync(Guid agentId, Guid turnId, string gcId, string text, CancellationToken ct) => Task.CompletedTask;

        public Task<AgentPostResult> PostWithRefsAsync(Guid agentId, Guid turnId, string gcId, string text, AgentPostOrigin origin, IReadOnlyList<AgentPostRef> refs, CancellationToken ct)
        {
            if (Refuse)
            {
                throw new AgentPostRefusedException(GuardKind.PingPong, "no");
            }

            Posts.Add((gcId, text, refs));
            return Task.FromResult(new AgentPostResult(Posts.Count, false));
        }
    }

    private sealed class FakeDirectory(params GcMentionMember[] members) : IGcMentionDirectory
    {
        public Task<GcMentionRoster> LoadAsync(Guid gcId, CancellationToken ct) => Task.FromResult(new GcMentionRoster(Guid.NewGuid(), members));
    }

    private static (TeamChatPoster Poster, FakeSink Sink) Poster(params GcMentionMember[] members)
    {
        var sink = new FakeSink();
        return (new TeamChatPoster(new AgentPinger(sink, new FakeDirectory(members)), new TeamChatOptions()), sink);
    }

    private static ToolCallContext Ctx() => new(_me, Guid.NewGuid(), Guid.NewGuid(), 0, _gc);

    [Fact]
    public async Task A_ping_puts_the_handle_in_front_and_attaches_the_references()
    {
        var (poster, sink) = Poster(new GcMentionMember(_me, "charles"), new GcMentionMember(_dana, "dana"), new GcMentionMember(_lee, "lee"));
        var refs = new[] { new AgentPostRef("task", Guid.NewGuid().ToString("D")) };

        var outcome = await poster.PostAsync(_me, Guid.NewGuid(), _gc, [_dana, _lee, _dana], "please review", refs, new AgentPostOrigin(null, null), TestContext.Current.CancellationToken);

        Assert.Equal(AgentPingStatus.Posted, outcome.Status);
        Assert.Equal("@dana @lee please review", sink.Posts.Single().Text);
        Assert.Equal(refs, sink.Posts.Single().Refs);
    }

    [Fact]
    public async Task A_ping_is_refused_when_the_caller_or_target_is_not_in_the_chat_or_has_no_handle()
    {
        var (notMember, _) = Poster(new GcMentionMember(_dana, "dana"));
        Assert.Equal(AgentPingStatus.NotAMember, (await notMember.PostAsync(_me, Guid.NewGuid(), _gc, [], "hi", [], new AgentPostOrigin(null, null), TestContext.Current.CancellationToken)).Status);

        var (noTarget, sink) = Poster(new GcMentionMember(_me, "charles"));
        Assert.Equal(AgentPingStatus.TargetNotAMember, (await noTarget.PostAsync(_me, Guid.NewGuid(), _gc, [_dana], "hi", [], new AgentPostOrigin(null, null), TestContext.Current.CancellationToken)).Status);

        var (noHandle, _) = Poster(new GcMentionMember(_me, "charles"), new GcMentionMember(_dana, ""));
        Assert.Equal(AgentPingStatus.NoHandle, (await noHandle.PostAsync(_me, Guid.NewGuid(), _gc, [_dana], "hi", [], new AgentPostOrigin(null, null), TestContext.Current.CancellationToken)).Status);
        Assert.Empty(sink.Posts);
    }

    [Fact]
    public async Task A_post_over_the_size_limit_or_refused_by_the_loop_guard_writes_nothing()
    {
        var (poster, sink) = Poster(new GcMentionMember(_me, "charles"), new GcMentionMember(_dana, "dana"));
        Assert.Equal(AgentPingStatus.InvalidMessage, (await poster.PostAsync(_me, Guid.NewGuid(), _gc, [_dana], new string('x', 5000), [], new AgentPostOrigin(null, null), TestContext.Current.CancellationToken)).Status);
        Assert.Equal(AgentPingStatus.InvalidMessage, (await poster.PostAsync(_me, Guid.NewGuid(), _gc, [_dana], "  ", [], new AgentPostOrigin(null, null), TestContext.Current.CancellationToken)).Status);
        sink.Refuse = true;
        Assert.Equal(AgentPingStatus.Refused, (await poster.PostAsync(_me, Guid.NewGuid(), _gc, [_dana], "hi", [], new AgentPostOrigin(null, null), TestContext.Current.CancellationToken)).Status);
        Assert.Empty(sink.Posts);
    }

    [Fact]
    public async Task The_ping_tool_posts_in_the_turn_gc_and_checks_its_arguments()
    {
        var (poster, sink) = Poster(new GcMentionMember(_me, "charles"), new GcMentionMember(_dana, "dana"));
        var tool = new GcPingTool(poster, null);

        var ok = await tool.ExecuteAsync(Parse($$"""{"message":"review please","toAgentIds":["{{_dana}}"],"objective":"roadmap/objectives/a.md","prUrl":"https://example.test/pr/1"}"""), Ctx(), TestContext.Current.CancellationToken);
        Assert.Contains("\"status\":\"posted\"", ok, StringComparison.Ordinal);
        Assert.Equal(_gc.ToString("D"), sink.Posts.Single().Gc);
        Assert.Equal(["vault_doc", "pr"], sink.Posts.Single().Refs.Select(r => r.Kind));

        Assert.Contains("invalid_arguments", await tool.ExecuteAsync(Parse("""{"message":"x","prUrl":"http://nope"}"""), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("invalid_arguments", await tool.ExecuteAsync(Parse("""{"toAgentIds":["x"]}"""), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("no_gc", await tool.ExecuteAsync(Parse("""{"message":"x"}"""), new ToolCallContext(_me, Guid.NewGuid(), Guid.NewGuid()), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("unknown_task", await tool.ExecuteAsync(Parse($$"""{"message":"x","taskId":"{{Guid.NewGuid()}}"}"""), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public void The_ledger_caps_per_agent_and_in_total_and_rolls_over_at_midnight()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 12, 23, 0, 0, TimeSpan.Zero));
        var ledger = new StartLedger(clock);
        Assert.True(ledger.TryTake(_me, 2, 3));
        Assert.True(ledger.TryTake(_me, 2, 3));
        Assert.False(ledger.TryTake(_me, 2, 3));
        Assert.True(ledger.TryTake(_dana, 2, 3));
        Assert.False(ledger.TryTake(_lee, 2, 3));
        ledger.Release(_dana);
        Assert.True(ledger.TryTake(_lee, 2, 3));
        clock.Now = clock.Now.AddHours(2);
        Assert.True(ledger.TryTake(_me, 2, 3));
    }

    [Fact]
    public async Task The_start_tool_refuses_before_it_creates_anything()
    {
        var (poster, sink) = Poster();
        var objectives = new FakeObjectives(new IntakeObjective("roadmap/objectives/a.md", "A", RoadmapStatus.Active, 0, 0, true), new IntakeObjective("roadmap/objectives/old.md", "Old", RoadmapStatus.Done, 0, 0, true));
        GcStartTool Make(TeamChatOptions o) => new(null!, null!, null!, objectives, null, poster, null, new StartLedger(TimeProvider.System), o, TimeProvider.System);
        var members = $"[\"{_dana}\"]";

        Assert.Contains("mode_off", await Make(new()).ExecuteAsync(Parse($$"""{"title":"t","message":"m","memberAgentIds":{{members}},"objective":"roadmap/objectives/a.md"}"""), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        var on = new TeamChatOptions { Enabled = true };
        Assert.Contains("no_objective", await Make(on).ExecuteAsync(Parse($$"""{"title":"t","message":"m","memberAgentIds":{{members}}}"""), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("unknown_objective", await Make(on).ExecuteAsync(Parse($$"""{"title":"t","message":"m","memberAgentIds":{{members}},"objective":"nope"}"""), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("objective_closed", await Make(on).ExecuteAsync(Parse($$"""{"title":"t","message":"m","memberAgentIds":{{members}},"objective":"roadmap/objectives/old.md"}"""), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("invalid_arguments", await Make(on).ExecuteAsync(Parse("""{"title":"t","message":"m","memberAgentIds":[]}"""), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("invalid_arguments", await Make(new() { Enabled = true, MaxMembers = 1 }).ExecuteAsync(Parse($$"""{"title":"t","message":"m","memberAgentIds":["{{_dana}}","{{_lee}}"]}"""), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Empty(sink.Posts);
    }

    [Fact]
    public async Task The_start_tool_makes_no_chat_when_a_member_has_no_handle_and_posts_a_refused_opening_on_retry()
    {
        var owner = Guid.NewGuid();
        var gcs = new FakeEnsurer();
        var agents = new FakeAgents(_dana, _lee);
        var objectives = new FakeObjectives(new IntakeObjective("roadmap/objectives/a.md", "A", RoadmapStatus.Active, 0, 0, true));
        var sink = new FakeSink();
        var directory = new FakeDirectory(new GcMentionMember(_me, "charles"), new GcMentionMember(_dana, "dana"), new GcMentionMember(_lee, "lee"));
        var poster = new TeamChatPoster(new AgentPinger(sink, directory), new TeamChatOptions());
        var ledger = new StartLedger(TimeProvider.System);
        var on = new TeamChatOptions { Enabled = true };
        var body = $$"""{"title":"t","message":"m","memberAgentIds":["{{_dana}}"],"objective":"roadmap/objectives/a.md"}""";

        // No handle can be given to Dana: nothing is created, so no empty chat exists.
        var noHandle = new GcStartTool(gcs, new FakeOwner(owner), agents, objectives, null, poster, new FakeHandles(null), ledger, on, TimeProvider.System);
        Assert.Contains("no_handle", await noHandle.ExecuteAsync(Parse(body), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Empty(gcs.Created);
        Assert.Empty(sink.Posts);

        // The loop guard refuses the opening: the chat exists, and the same call again posts the opening instead of answering duplicate.
        var tool = new GcStartTool(gcs, new FakeOwner(owner), agents, objectives, null, poster, new FakeHandles("dana"), ledger, on, TimeProvider.System);
        sink.Refuse = true;
        Assert.Contains("post_refused", await tool.ExecuteAsync(Parse(body), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Single(gcs.Created);
        sink.Refuse = false;
        var again = await tool.ExecuteAsync(Parse(body), Ctx(), TestContext.Current.CancellationToken);
        Assert.Contains("\"status\":\"started\"", again, StringComparison.Ordinal);
        Assert.Equal("@dana m", sink.Posts.Single().Text);
        Assert.Contains("duplicate", await tool.ExecuteAsync(Parse(body), Ctx(), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Single(sink.Posts);
    }

    private sealed class FakeEnsurer : IGcEnsurer
    {
        public List<Guid> Created { get; } = [];

        public Task<bool> EnsureAsync(GcCreateRequest request, CancellationToken ct = default) => Task.FromResult(!Created.Contains(request.GcId) && Add(request.GcId));

        private bool Add(Guid id)
        {
            Created.Add(id);
            return true;
        }
    }

    private sealed class FakeOwner(Guid id) : IFirstRunOwner
    {
        public Task<Guid?> GetOwnerPrincipalIdAsync(CancellationToken cancellationToken = default) => Task.FromResult<Guid?>(id);
    }

    private sealed class FakeHandles(string? handle) : IAgentHandleAssigner
    {
        public Task<string?> EnsureAgentHandleAsync(Guid agentId, string name, CancellationToken ct = default) => Task.FromResult(handle);
    }

    private sealed class FakeAgents(params Guid[] ids) : IAgentStore
    {
        public Task<Guid> CreateAsync(string name, Guid? soulVersionId = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Guid>>(ids);

        public Task<AgentRecord?> GetAsync(Guid agentId, CancellationToken ct = default) =>
            Task.FromResult<AgentRecord?>(ids.Contains(agentId) ? new AgentRecord(agentId, "Dana", null, AgentState.Active, DateTimeOffset.UnixEpoch) : null);

        public Task<bool> SetStateAsync(Guid agentId, AgentState fromState, AgentState toState, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AgentListing?> GetListingAsync(Guid agentId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<AgentListing>> ListActiveAgentsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static JsonElement Parse(string json) => JsonElement.Parse(json);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeObjectives(params IntakeObjective[] items) : IIntakeObjectives
    {
        public Task<IReadOnlyList<IntakeObjective>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<IntakeObjective>>(items);
    }
}
