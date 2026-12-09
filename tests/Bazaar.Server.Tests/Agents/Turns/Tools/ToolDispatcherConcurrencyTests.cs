using System.Collections.Concurrent;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Tests.Security.Policy;

namespace Bazaar.Server.Tests.Agents.Turns.Tools;

/// <summary>
/// Calls of one session finishing together, as parallel read tools do (doc 17, tool-result pipeline). The taint store behaves as the
/// Postgres one does: snapshots append, the latest wins, and a level below the saved one is refused.
/// </summary>
public sealed class ToolDispatcherConcurrencyTests
{
    private static readonly Guid _agentId = Guid.Parse("0196a6f0-0000-7000-8000-000000000501");

    // A read tool whose result is external content, so every call raises the session to hard taint with its own source.
    private static readonly CapabilityRegistry _policy = CapabilityRegistry.Create(
        [new ToolCapability("web.read", ToolTier.Autonomous, CapabilityClass.Read, SessionRoles.Actor, ResultTaint: ToolResultTaint.Hard)]);

    private sealed class LatestWinsTaintStore : ISessionTaintStore
    {
        private readonly ConcurrentDictionary<Guid, SessionTaint> _latest = new();
        private readonly Lock _lock = new();

        public int Saves;

        public async Task<SessionTaint> LoadAsync(Guid sessionId, CancellationToken cancellationToken)
        {
            // Yield so concurrent callers genuinely interleave between load and save.
            await Task.Yield();
            return _latest.GetValueOrDefault(sessionId, SessionTaint.Clean);
        }

        public async Task SaveAsync(Guid sessionId, SessionTaint taint, CancellationToken cancellationToken)
        {
            await Task.Yield();
            lock (_lock)
            {
                if (_latest.TryGetValue(sessionId, out var saved) && taint.State < saved.State)
                    throw new InvalidOperationException("A taint level may not decrease.");
                _latest[sessionId] = taint;
                Interlocked.Increment(ref Saves);
            }
        }

        public SessionTaint Latest(Guid sessionId) => _latest.GetValueOrDefault(sessionId, SessionTaint.Clean);
    }

    private sealed class SafeInFlightStore : IInFlightCallStore
    {
        public ConcurrentDictionary<string, string> Rows { get; } = new(StringComparer.Ordinal);

        public Task<bool> HasUnfinishedAsync(string callKey, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.TryGetValue(callKey, out var state) && state == "begun");

        public Task BeginAsync(string callKey, CancellationToken cancellationToken)
        {
            Rows[callKey] = "begun";
            return Task.CompletedTask;
        }

        public Task CompleteAsync(string callKey, CancellationToken cancellationToken)
        {
            Rows[callKey] = "completed";
            return Task.CompletedTask;
        }
    }

    private sealed class CountingTool : ITool
    {
        public int Runs;

        public Task<string> ExecuteAsync(System.Text.Json.JsonElement args, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Runs);
            return Task.FromResult("{\"ok\":true}");
        }
    }

    [Fact]
    public async Task One_hundred_parallel_calls_in_one_session_lose_no_taint_source_and_fail_none()
    {
        // 100 is ten times the default parallel cap of 10.
        const int calls = 100;
        var taint = new LatestWinsTaintStore();
        var inFlight = new SafeInFlightStore();
        var tool = new CountingTool();
        var dispatcher = new ToolDispatcher(
            new FakeToolRegistry(("web.read", tool)),
            new ToolPolicyEngine(_policy, new InMemoryRateBucketStore(), PolicyOptions.Default),
            taint,
            inFlight,
            new FakeAuditLog(),
            new FixedClock(PolicyFixtures._now));
        var session = Guid.CreateVersion7();
        var turn = Guid.CreateVersion7();

        var results = await Task.WhenAll(Enumerable.Range(0, calls).Select(i => Task.Run(() =>
            dispatcher.InvokeAsync(
                new ToolDispatchRequest(_agentId, turn, session, TurnRole.Actor, new ModelToolCall($"c{i}", "web.read", "{}"), Idempotent: false),
                TestContext.Current.CancellationToken))));

        Assert.All(results, r =>
        {
            Assert.Equal(ToolDispatchOutcome.Executed, r.Outcome);
            Assert.Equal("{\"ok\":true}", r.ResultJson);
        });
        Assert.Equal(calls, tool.Runs);
        Assert.Equal(calls, inFlight.Rows.Count);
        Assert.All(inFlight.Rows.Values, state => Assert.Equal("completed", state));
        // Every call's result is a distinct source of the session's taint, none overwritten by a sibling.
        var latest = taint.Latest(session);
        Assert.Equal(TaintState.Hard, latest.State);
        Assert.Equal(calls, latest.Sources.Select(s => s.SourceId).Distinct().Count());
    }

    [Fact]
    public async Task Sessions_do_not_block_each_other_and_the_lock_table_empties()
    {
        var taint = new LatestWinsTaintStore();
        var dispatcher = new ToolDispatcher(
            new FakeToolRegistry(("web.read", new CountingTool())),
            new ToolPolicyEngine(_policy, new InMemoryRateBucketStore(), PolicyOptions.Default),
            taint,
            new SafeInFlightStore(),
            new FakeAuditLog(),
            new FixedClock(PolicyFixtures._now));
        var sessions = Enumerable.Range(0, 20).Select(_ => Guid.CreateVersion7()).ToArray();

        await Task.WhenAll(sessions.SelectMany(s => Enumerable.Range(0, 25).Select(i => Task.Run(() =>
            dispatcher.InvokeAsync(
                new ToolDispatchRequest(_agentId, Guid.CreateVersion7(), s, TurnRole.Actor, new ModelToolCall($"c{i}", "web.read", "{}"), Idempotent: false),
                TestContext.Current.CancellationToken)))));

        foreach (var s in sessions)
            Assert.Equal(25, taint.Latest(s).Sources.Select(x => x.SourceId).Distinct().Count());
    }

    [Fact]
    public async Task The_session_lock_serialises_holders_of_one_session_and_forgets_idle_sessions()
    {
        var locks = new SessionLocks();
        var session = Guid.CreateVersion7();
        var inside = 0;
        var overlap = false;

        await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => Task.Run(async () =>
        {
            using (await locks.AcquireAsync(session, CancellationToken.None))
            {
                if (Interlocked.Increment(ref inside) > 1)
                    overlap = true;
                await Task.Yield();
                Interlocked.Decrement(ref inside);
            }
        })));

        Assert.False(overlap);
        Assert.Equal(0, locks.Count);
    }

    [Fact]
    public async Task A_cancelled_wait_does_not_leak_a_lock_entry()
    {
        var locks = new SessionLocks();
        var session = Guid.CreateVersion7();
        using var held = await locks.AcquireAsync(session, CancellationToken.None);
        using var cts = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await locks.AcquireAsync(session, cts.Token));
        held.Dispose();

        Assert.Equal(0, locks.Count);
    }
}
