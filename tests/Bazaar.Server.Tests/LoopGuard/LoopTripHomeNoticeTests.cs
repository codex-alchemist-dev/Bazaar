using Bazaar.LoopGuard.Abstractions;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.LoopGuard;
using Bazaar.Server.WorkLife;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.LoopGuard;

/// <summary>
/// A loop-guard trip that has no GC (a card trigger turn, an agent never woken by a GC line) is not silent: it posts one visible line with an
/// @mention in the agent's home GC (docs/design/15 "Loop guards", docs/design/09 "Home GC"; owner rule: GCs are visible, no side channels).
/// </summary>
public sealed class LoopTripHomeNoticeTests
{
    private sealed class FakeEvents : IGuardEventStore
    {
        public int Recorded { get; private set; }

        public Task RecordAsync(Guid gcId, string kind, string countersJson, CancellationToken cancellationToken)
        {
            Recorded++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeWriter : IGcLogWriter
    {
        public int Appends { get; private set; }

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken cancellationToken)
        {
            Appends++;
            throw new InvalidOperationException("no GC to write to");
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeGate : IPsychWardGate
    {
        public int Admitted { get; private set; }

        public Task AdmitAsync(LoopTrip trip, CancellationToken cancellationToken)
        {
            Admitted++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHome(bool fail = false) : IAgentHomeGcPinger
    {
        public List<(Guid Agent, string Key, string Text)> Posts { get; } = [];

        public Task<HomeGcPostOutcome> PostMentioningAsync(Guid agentId, string clientMessageId, string text, CancellationToken ct)
        {
            Posts.Add((agentId, clientMessageId, text));
            return fail ? throw new InvalidOperationException("home gc down") : Task.FromResult(HomeGcPostOutcome.Posted);
        }
    }

    private static LoopTripRecorder Make(FakeHome home, FakeEvents events, FakeGate gate, FakeWriter? writer = null) =>
        new(events, writer ?? new FakeWriter(), gate, NullLogger<LoopTripRecorder>.Instance, new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddDays(1)), homeGc: home);

    [Fact]
    public async Task A_trip_with_no_gc_posts_one_mentioning_line_per_agent_in_the_home_gc()
    {
        var home = new FakeHome();
        var events = new FakeEvents();
        var gate = new FakeGate();
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();

        await Make(home, events, gate).HandleAsync(new LoopTrip(LoopTrip.NoGc, "repeat_tool_call", "the same call 6 times", [a, b]), TestContext.Current.CancellationToken);

        Assert.Equal(2, home.Posts.Count);
        Assert.Equal([a, b], home.Posts.Select(p => p.Agent).Order());
        Assert.All(home.Posts, p => Assert.Contains("repeat_tool_call", p.Text, StringComparison.Ordinal));
        Assert.Equal(2, home.Posts.Select(p => p.Key).Distinct().Count());
        Assert.Equal(1, events.Recorded);
        Assert.Equal(1, gate.Admitted);
    }

    [Fact]
    public async Task A_trip_with_a_gc_posts_in_that_gc_and_not_in_the_home_gc()
    {
        var home = new FakeHome();
        var writer = new FakeWriter();

        await Make(home, new FakeEvents(), new FakeGate(), writer).HandleAsync(new LoopTrip(Guid.CreateVersion7(), "ping_pong", "alternating", [Guid.CreateVersion7()]), TestContext.Current.CancellationToken);

        Assert.Equal(1, writer.Appends);
        Assert.Empty(home.Posts);
    }

    [Fact]
    public async Task A_home_gc_that_fails_never_hides_the_guard_event_or_the_ward_admission()
    {
        var home = new FakeHome(fail: true);
        var events = new FakeEvents();
        var gate = new FakeGate();

        await Make(home, events, gate).HandleAsync(new LoopTrip(LoopTrip.NoGc, "wakes_per_hour", "31 wakes", [Guid.CreateVersion7()]), TestContext.Current.CancellationToken);

        Assert.Equal(1, events.Recorded);
        Assert.Equal(1, gate.Admitted);
    }
}
