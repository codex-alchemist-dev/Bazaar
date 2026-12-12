using Bazaar.Server.GcPing;
using Bazaar.Server.Interrupts;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;

namespace Bazaar.Server.WorkLife.Emergency.Tests;

/// <summary>The owner emergency tag calls an agent in and says so in the chat (doc 09 WP10, C35).</summary>
public sealed class EmergencyBypassObserverTests
{
    private static readonly Guid _agent = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid _gc = Guid.Parse("00000000-0000-7000-8000-0000000000c1");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeBypass(EmergencyOutcome outcome) : IEmergencyBypass
    {
        public List<(Guid Agent, bool Curfew, bool Break)> Calls { get; } = [];

        public ValueTask<EmergencyOutcome> BypassAsync(Guid agentId, bool bypassCurfew, bool bypassBreak, CancellationToken ct)
        {
            Calls.Add((agentId, bypassCurfew, bypassBreak));
            return ValueTask.FromResult(outcome);
        }
    }

    private sealed class FakePinger : IGcPinger
    {
        public List<(Guid Gc, string Key, IReadOnlyList<PingPart> Parts)> Posts { get; } = [];

        public Task<Bazaar.Server.Agents.Turns.Posting.GcMentionRoster> MembersAsync(Guid gcId, CancellationToken ct) => throw new NotSupportedException();

        public Task<PingResult> PostAsync(Guid gcId, Guid sealAsAgentId, string key, IReadOnlyList<PingPart> parts, CancellationToken ct)
        {
            Posts.Add((gcId, key, parts));
            return Task.FromResult(new PingResult(true, false, 1, [sealAsAgentId], []));
        }

        public Task<bool> JoinAsync(Guid gcId, Guid principalId, string key, CancellationToken ct) => throw new NotSupportedException();
    }

    private static InterruptFrame Frame(InterruptSource source, bool emergency) =>
        new(Guid.NewGuid(), _agent, null, source, "prod is down", _gc, InterruptFrameState.Active, DateTimeOffset.UnixEpoch, null, 1, emergency);

    private static EmergencyBypassObserver Observer(IEmergencyBypass bypass, FakePinger pinger) =>
        new(bypass, pinger, (_, _) => Task.FromResult<string?>("Ada"));

    [Fact]
    public async Task An_owner_emergency_calls_the_agent_in_and_the_chat_shows_why()
    {
        var bypass = new FakeBypass(EmergencyOutcome.BypassedVacation);
        var pinger = new FakePinger();

        await Observer(bypass, pinger).OnPushedAsync(Frame(InterruptSource.Owner, emergency: true), Ct);

        Assert.Equal([(_agent, true, true)], bypass.Calls);
        var post = Assert.Single(pinger.Posts);
        Assert.Equal(_gc, post.Gc);
        Assert.IsType<MentionPart>(post.Parts[0]);
        Assert.Equal(_agent, ((MentionPart)post.Parts[0]).PrincipalId);
        var text = ((TextPart)post.Parts[1]).Value;
        Assert.Contains("on vacation", text, StringComparison.Ordinal);
        Assert.Contains("emergency", text, StringComparison.Ordinal);
        Assert.Contains("provider limit", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(InterruptSource.Owner, false)]
    [InlineData(InterruptSource.SystemBuild, true)]
    [InlineData(InterruptSource.SystemSecurity, true)]
    public async Task An_untagged_owner_push_and_every_system_push_leave_vacation_alone(InterruptSource source, bool emergency)
    {
        var bypass = new FakeBypass(EmergencyOutcome.BypassedVacation);
        var pinger = new FakePinger();

        await Observer(bypass, pinger).OnPushedAsync(Frame(source, emergency), Ct);

        Assert.Empty(bypass.Calls);
        Assert.Empty(pinger.Posts);
    }

    [Theory]
    [InlineData(EmergencyOutcome.AlreadyOnShift)]
    [InlineData(EmergencyOutcome.UnknownAgent)]
    [InlineData(EmergencyOutcome.NotBypassed)]
    public async Task Nothing_is_said_when_nothing_changed(EmergencyOutcome outcome)
    {
        var pinger = new FakePinger();

        await Observer(new FakeBypass(outcome), pinger).OnPushedAsync(Frame(InterruptSource.Owner, emergency: true), Ct);

        Assert.Empty(pinger.Posts);
    }

    [Fact]
    public async Task The_message_key_is_the_frame_so_a_repeat_writes_nothing_new()
    {
        var pinger = new FakePinger();
        var frame = Frame(InterruptSource.Owner, emergency: true);
        var observer = Observer(new FakeBypass(EmergencyOutcome.BypassedOffShift), pinger);

        await observer.OnPushedAsync(frame, Ct);
        await observer.OnPushedAsync(frame, Ct);

        Assert.All(pinger.Posts, p => Assert.Equal($"emergency:{frame.Id:N}", p.Key));
    }

    [Fact]
    public async Task A_failed_bypass_never_throws_into_the_interrupt_push()
    {
        var observer = new EmergencyBypassObserver(new ThrowingBypass(), new FakePinger(), (_, _) => Task.FromResult<string?>(null));

        await observer.OnPushedAsync(Frame(InterruptSource.Owner, emergency: true), Ct);
    }

    private sealed class ThrowingBypass : IEmergencyBypass
    {
        public ValueTask<EmergencyOutcome> BypassAsync(Guid agentId, bool bypassCurfew, bool bypassBreak, CancellationToken ct) =>
            throw new InvalidOperationException("boom");
    }
}
