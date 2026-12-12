using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;

namespace Bazaar.Server.GcPing.Tests;

public sealed class AgentPingerTests
{
    private sealed class FakeDirectory(GcMentionRoster roster) : IGcMentionDirectory
    {
        public Task<GcMentionRoster> LoadAsync(Guid gcId, CancellationToken ct) => Task.FromResult(roster);
    }

    private sealed class FakeSink : IAgentRefPostSink
    {
        public readonly List<(Guid Agent, string Gc, string Text, IReadOnlyList<AgentPostRef> Refs)> Posts = [];
        public Exception? Throw;
        public long NextSeq = 42;

        public Task PostAsync(Guid agentId, Guid turnId, string gcId, string text, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<AgentPostResult> PostWithRefsAsync(
            Guid agentId, Guid turnId, string gcId, string text, AgentPostOrigin origin, IReadOnlyList<AgentPostRef> refs, CancellationToken cancellationToken)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            Posts.Add((agentId, gcId, text, refs));
            return Task.FromResult(new AgentPostResult(NextSeq, false));
        }
    }

    private static readonly Guid _gc = Guid.NewGuid();
    private static readonly Guid _caller = Guid.NewGuid();
    private static readonly Guid _bob = Guid.NewGuid();
    private static readonly Guid _carol = Guid.NewGuid();
    private static readonly AgentPostOrigin _origin = new(null, null);

    private static GcMentionRoster Roster(params GcMentionMember[] members) => new(Guid.NewGuid(), members);

    private static GcMentionRoster Standard() =>
        Roster(new GcMentionMember(_caller, "caller"), new GcMentionMember(_bob, "bob"), new GcMentionMember(_carol, "carol"));

    private static AgentPinger Pinger(FakeSink? sink, GcMentionRoster roster) => new(sink, new FakeDirectory(roster));

    [Fact]
    public async Task Without_a_sink_or_a_directory_the_ping_is_unavailable()
    {
        var noSink = new AgentPinger(null, new FakeDirectory(Standard()));
        var noDirectory = new AgentPinger(new FakeSink(), null);

        Assert.Equal(AgentPingStatus.Unavailable, (await noSink.CheckAsync(_caller, _gc, [_bob], TestContext.Current.CancellationToken)).Status);
        Assert.Equal(AgentPingStatus.Unavailable, (await noDirectory.CheckAsync(_caller, _gc, [_bob], TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task A_caller_who_is_not_an_active_member_cannot_ping()
    {
        var pinger = Pinger(new FakeSink(), Roster(new GcMentionMember(_bob, "bob")));

        Assert.Equal(AgentPingStatus.NotAMember, (await pinger.CheckAsync(_caller, _gc, [_bob], TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task A_target_who_is_not_an_active_member_refuses_the_whole_ping()
    {
        var sink = new FakeSink();
        var pinger = Pinger(sink, Standard());

        var outcome = await pinger.PostAsync(_caller, Guid.NewGuid(), _gc, [_bob, Guid.NewGuid()], "hi", [], _origin, 1000, TestContext.Current.CancellationToken);

        Assert.Equal(AgentPingStatus.TargetNotAMember, outcome.Status);
        Assert.Empty(sink.Posts);
    }

    [Fact]
    public async Task A_target_with_a_blank_handle_cannot_be_pinged()
    {
        var pinger = Pinger(new FakeSink(), Roster(new GcMentionMember(_caller, "caller"), new GcMentionMember(_bob, "   ")));

        Assert.Equal(AgentPingStatus.NoHandle, (await pinger.CheckAsync(_caller, _gc, [_bob], TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task Pinging_yourself_and_listing_a_target_twice_pings_them_once()
    {
        var outcome = await Pinger(new FakeSink(), Standard()).CheckAsync(_caller, _gc, [_caller, _bob, _bob], TestContext.Current.CancellationToken);

        Assert.Equal(AgentPingStatus.Posted, outcome.Status);
        Assert.Equal(["bob"], outcome.Handles);
    }

    [Fact]
    public async Task A_check_never_posts()
    {
        var sink = new FakeSink();

        await Pinger(sink, Standard()).CheckAsync(_caller, _gc, [_bob], TestContext.Current.CancellationToken);

        Assert.Empty(sink.Posts);
    }

    [Fact]
    public async Task A_post_leads_with_the_handles_in_order_and_trims_the_text()
    {
        var sink = new FakeSink();

        var outcome = await Pinger(sink, Standard()).PostAsync(_caller, Guid.NewGuid(), _gc, [_bob, _carol], "  please look  ", [], _origin, 1000, TestContext.Current.CancellationToken);

        Assert.Equal(AgentPingStatus.Posted, outcome.Status);
        Assert.Equal(42, outcome.Seq);
        Assert.Equal(["bob", "carol"], outcome.Handles);
        Assert.Equal("@bob @carol please look", Assert.Single(sink.Posts).Text);
    }

    [Fact]
    public async Task The_references_are_passed_through_to_the_sink()
    {
        var sink = new FakeSink();
        var refs = new List<AgentPostRef> { new("kanban-card", "card-1") };

        await Pinger(sink, Standard()).PostAsync(_caller, Guid.NewGuid(), _gc, [_bob], "see card", refs, _origin, 1000, TestContext.Current.CancellationToken);

        Assert.Equal("kanban-card", Assert.Single(Assert.Single(sink.Posts).Refs).Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n ")]
    [InlineData("hello\0world")]
    public async Task Empty_or_nul_text_is_refused_and_nothing_is_posted(string text)
    {
        var sink = new FakeSink();

        var outcome = await Pinger(sink, Standard()).PostAsync(_caller, Guid.NewGuid(), _gc, [_bob], text, [], _origin, 1000, TestContext.Current.CancellationToken);

        Assert.Equal(AgentPingStatus.InvalidMessage, outcome.Status);
        Assert.Empty(sink.Posts);
    }

    [Fact]
    public async Task The_size_limit_counts_the_handles_prefix_in_utf8_bytes()
    {
        // "@bob " is five bytes, then six two-byte characters: eleven bytes of text plus the prefix is 17 bytes.
        var text = new string('é', 6);
        var sink = new FakeSink();
        var pinger = Pinger(sink, Standard());

        Assert.Equal(AgentPingStatus.InvalidMessage, (await pinger.PostAsync(_caller, Guid.NewGuid(), _gc, [_bob], text, [], _origin, 16, TestContext.Current.CancellationToken)).Status);
        Assert.Equal(AgentPingStatus.Posted, (await pinger.PostAsync(_caller, Guid.NewGuid(), _gc, [_bob], text, [], _origin, 17, TestContext.Current.CancellationToken)).Status);
        Assert.Single(sink.Posts);
    }

    [Fact]
    public async Task A_refusal_from_the_sink_is_reported_as_refused()
    {
        var sink = new FakeSink { Throw = new AgentPostRefusedException(GuardKind.PingPong, "loop guard") };

        var outcome = await Pinger(sink, Standard()).PostAsync(_caller, Guid.NewGuid(), _gc, [_bob], "hi", [], _origin, 1000, TestContext.Current.CancellationToken);

        Assert.Equal(AgentPingStatus.Refused, outcome.Status);
    }
}
