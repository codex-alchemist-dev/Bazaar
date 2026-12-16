using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Start;
using Bazaar.Server.WorkLife;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Agents.Scheduling;

/// <summary>Pure tests for <see cref="InboxAgentScheduler"/>: fake readers, guard and runner, no PostgreSQL.</summary>
public sealed class InboxAgentSchedulerTests
{
    private readonly FakeDueInboxReader _inbox = new();
    private readonly FakeTurnRunner _runner = new();
    private readonly FakeLoopGuard _guard = new();
    private readonly FakeTimeProvider _time = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AgentSchedulerOptions Options(int maxConcurrentTurns = 4, int maxAgentsPerPass = 20, TimeSpan? backoff = null) => new()
    {
        Enabled = true,
        HolderPrefix = "wake",
        MaxConcurrentTurns = maxConcurrentTurns,
        MaxAgentsPerPass = maxAgentsPerPass,
        MaxItemsPerTurn = 7,
        GuardTripBackoff = backoff ?? TimeSpan.FromMinutes(5),
        FailedTurnBackoffJitter = 0,
    };

    private InboxAgentScheduler Scheduler(IDueAgentReader due, AgentSchedulerOptions? options = null, IAgentAvailabilityReader? availability = null, params IAsyncAgentWakeGate[] gates) => new(
        due,
        new TurnStarter(_inbox, new NoWakeChainDepthSource(), _runner, new TurnStarterOptions()),
        _guard,
        new FixedGrants(["tool.a"]),
        options ?? Options(),
        _time,
        NullLogger<InboxAgentScheduler>.Instance,
        availability: availability,
        asyncGates: gates,
        trips: _trips,
        lastGc: _lastGc);

    private Bazaar.Server.Agents.Scheduling.IAgentLastGcSource? _lastGc;

    private sealed class FixedLastGc(Guid gc) : Bazaar.Server.Agents.Scheduling.IAgentLastGcSource
    {
        public Task<Guid?> LastGcAsync(Guid agentId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(gc);
    }

    [Fact]
    public async Task A_wake_trip_carries_the_agents_last_gc_so_the_notice_lands_there()
    {
        var agent = Guid.CreateVersion7();
        var gc = Guid.CreateVersion7();
        _guard.Tripped.Add(agent);
        var trips = new RecordingTrips();
        _trips = trips;
        _lastGc = new FixedLastGc(gc);

        await Scheduler(new FakeDueAgentReader(agent)).RunOnceAsync(Ct);

        Assert.Equal(gc, Assert.Single(trips.Trips).GcId);
    }

    private Bazaar.LoopGuard.Abstractions.ILoopTripHandler? _trips;

    private sealed class RecordingTrips : Bazaar.LoopGuard.Abstractions.ILoopTripHandler
    {
        public List<Bazaar.LoopGuard.Abstractions.LoopTrip> Trips { get; } = [];

        public Task HandleAsync(Bazaar.LoopGuard.Abstractions.LoopTrip trip, CancellationToken cancellationToken)
        {
            Trips.Add(trip);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_wake_trip_is_recorded_with_no_gc_and_still_holds_the_agent()
    {
        var agent = Guid.CreateVersion7();
        _guard.Tripped.Add(agent);
        var trips = new RecordingTrips();
        _trips = trips;

        await Scheduler(new FakeDueAgentReader(agent)).RunOnceAsync(Ct);

        var trip = Assert.Single(trips.Trips);
        Assert.False(trip.HasGc);
        Assert.Equal("wakes_per_hour", trip.Kind);
        Assert.Equal([agent], trip.AgentIds);
        Assert.Empty(_runner.Requests);
    }

    private sealed class FakeAvailability : IAgentAvailabilityReader
    {
        public Dictionary<Guid, AgentWakeAvailability> Resting { get; } = [];

        public List<Guid> Asked { get; } = [];

        public ValueTask<AgentWakeAvailability> GetAsync(Guid agentId, CancellationToken ct)
        {
            Asked.Add(agentId);
            return ValueTask.FromResult(Resting.TryGetValue(agentId, out var a) ? a : AgentWakeAvailability.Available);
        }
    }

    private static Guid[] Agents(int count) => [.. Enumerable.Range(0, count).Select(_ => Guid.CreateVersion7())];

    [Fact]
    public async Task No_due_agents_is_an_empty_pass_that_asks_no_guard_and_starts_no_turn()
    {
        var due = new FakeDueAgentReader();

        var pass = await Scheduler(due).RunOnceAsync(Ct);

        Assert.Equal(AgentSchedulerPass.Empty, pass);
        Assert.Equal([21], due.Limits); // the cap plus one look-ahead (nothing running)
        Assert.Empty(_guard.Wakes);
        Assert.Empty(_runner.Requests);
    }

    [Fact]
    public async Task Each_due_agent_gets_one_turn_built_from_the_options()
    {
        var agents = Agents(3);

        var pass = await Scheduler(new FakeDueAgentReader(agents)).RunOnceAsync(Ct);

        Assert.Equal(new AgentSchedulerPass(3, 3, 0, 0, 0, 0), pass);
        var requests = _runner.Requests;
        Assert.Equal(agents.Order(), requests.Select(r => r.AgentId).Order());
        Assert.All(requests, r =>
        {
            Assert.Equal($"wake:{r.AgentId:D}:{r.SessionId:N}", r.Holder);
            Assert.Equal(string.Empty, r.Route);
            Assert.Equal(TurnRole.Actor, r.Role);
            Assert.Equal(["tool.a"], r.ToolAllowlist);
            Assert.Equal(7, r.SessionId.Version);
        });
        Assert.Equal(3, requests.Select(r => r.SessionId).Distinct().Count());
        Assert.All(_guard.Wakes, w => Assert.Equal(WakeKind.Standard, w.Kind));
    }

    [Fact]
    public async Task A_resting_agent_is_not_woken_and_adds_nothing_to_the_guard_counters()
    {
        var agents = Agents(2);
        var availability = new FakeAvailability();
        availability.Resting[agents[0]] = AgentWakeAvailability.Resting("off shift", _time.GetUtcNow().AddHours(8));

        var pass = await Scheduler(new FakeDueAgentReader(agents), availability: availability).RunOnceAsync(Ct);

        Assert.Equal(1, pass.SkippedByAvailability);
        Assert.Equal(1, pass.TurnsStarted);
        Assert.Equal(agents[1], Assert.Single(_runner.Requests).AgentId);
        Assert.Equal(agents[1].ToString("D"), Assert.Single(_guard.Wakes).AgentId);
    }

    [Fact]
    public async Task An_onboarding_wake_is_offered_no_tool_and_any_other_wake_keeps_the_agents_grants()
    {
        var onboarding = Guid.CreateVersion7();
        var worker = Guid.CreateVersion7();
        _inbox.Items[onboarding] = [new InboxRow(Guid.CreateVersion7(), InboxKind.Onboarding, 1, null, null, "onboarding:x")];
        _inbox.Items[worker] = [new InboxRow(Guid.CreateVersion7(), InboxKind.Mention, 1, null, null, null)];
        var scheduler = Scheduler(new FakeDueAgentReader(onboarding, worker));

        await scheduler.RunOnceAsync(Ct);

        Assert.Empty(_runner.Requests.Single(r => r.AgentId == onboarding).ToolAllowlist);
        Assert.Equal(["tool.a"], _runner.Requests.Single(r => r.AgentId == worker).ToolAllowlist);
    }

    [Fact]
    public async Task A_resting_agent_is_woken_once_it_is_available_again()
    {
        var agent = Guid.CreateVersion7();
        var availability = new FakeAvailability();
        availability.Resting[agent] = AgentWakeAvailability.Resting("rate_limited");
        var scheduler = Scheduler(new FakeDueAgentReader(agent), availability: availability);

        await scheduler.RunOnceAsync(Ct);
        Assert.Empty(_runner.Requests);

        availability.Resting.Clear();
        var pass = await scheduler.RunOnceAsync(Ct);

        Assert.Equal(1, pass.TurnsStarted);
        Assert.Equal(agent, Assert.Single(_runner.Requests).AgentId);
    }

    [Fact]
    public async Task The_kill_switch_is_asked_before_availability()
    {
        var agent = Guid.CreateVersion7();
        var availability = new FakeAvailability();
        var scheduler = new InboxAgentScheduler(
            new FakeDueAgentReader(agent),
            new TurnStarter(_inbox, new NoWakeChainDepthSource(), _runner, new TurnStarterOptions()),
            _guard,
            new FixedGrants(["tool.a"]),
            Options(),
            _time,
            NullLogger<InboxAgentScheduler>.Instance,
            new DenyGate(),
            availability);

        var pass = await scheduler.RunOnceAsync(Ct);

        Assert.Equal(1, pass.SkippedByKillSwitch);
        Assert.Equal(0, pass.SkippedByAvailability);
        Assert.Empty(availability.Asked);
    }

    private sealed class AsyncGate(Func<Guid, WakeGateDecision> answer) : IAsyncAgentWakeGate
    {
        public List<Guid> Asked { get; } = [];

        public ValueTask<WakeGateDecision> CheckAsync(Guid agentId, CancellationToken cancellationToken)
        {
            Asked.Add(agentId);
            return ValueTask.FromResult(answer(agentId));
        }
    }

    [Fact]
    public async Task An_async_gate_denial_skips_the_agent_before_availability_and_the_guard()
    {
        var agents = Agents(2);
        var availability = new FakeAvailability();
        var gate = new AsyncGate(id => id == agents[0] ? WakeGateDecision.Deny("not acknowledged") : WakeGateDecision.Allow);

        var pass = await Scheduler(new FakeDueAgentReader(agents), availability: availability, gates: gate).RunOnceAsync(Ct);

        Assert.Equal(1, pass.SkippedByAsyncGate);
        Assert.Equal(1, pass.TurnsStarted);
        Assert.Equal(agents[1], Assert.Single(_runner.Requests).AgentId);
        Assert.Equal(agents[1], Assert.Single(availability.Asked));
        Assert.Equal(agents[1].ToString("D"), Assert.Single(_guard.Wakes).AgentId);
    }

    [Fact]
    public async Task Every_async_gate_must_allow_and_a_denial_stops_the_later_ones()
    {
        var agent = Guid.CreateVersion7();
        var first = new AsyncGate(_ => WakeGateDecision.Deny("no"));
        var second = new AsyncGate(_ => WakeGateDecision.Allow);

        var pass = await Scheduler(new FakeDueAgentReader(agent), gates: [first, second]).RunOnceAsync(Ct);

        Assert.Equal(1, pass.SkippedByAsyncGate);
        Assert.Empty(second.Asked);
        Assert.Empty(_runner.Requests);
    }

    [Fact]
    public async Task An_async_gate_that_throws_denies_the_wake_and_is_not_an_error()
    {
        var agent = Guid.CreateVersion7();
        var gate = new AsyncGate(_ => throw new InvalidOperationException("db down"));

        var pass = await Scheduler(new FakeDueAgentReader(agent), gates: gate).RunOnceAsync(Ct);

        Assert.Equal(1, pass.SkippedByAsyncGate);
        Assert.Equal(0, pass.Errors);
        Assert.Empty(_runner.Requests);
    }

    [Fact]
    public async Task The_kill_switch_is_asked_before_an_async_gate()
    {
        var agent = Guid.CreateVersion7();
        var gate = new AsyncGate(_ => WakeGateDecision.Allow);
        var scheduler = new InboxAgentScheduler(
            new FakeDueAgentReader(agent),
            new TurnStarter(_inbox, new NoWakeChainDepthSource(), _runner, new TurnStarterOptions()),
            _guard,
            new FixedGrants(["tool.a"]),
            Options(),
            _time,
            NullLogger<InboxAgentScheduler>.Instance,
            new DenyGate(),
            asyncGates: [gate]);

        var pass = await scheduler.RunOnceAsync(Ct);

        Assert.Equal(1, pass.SkippedByKillSwitch);
        Assert.Empty(gate.Asked);
    }

    private sealed class DenyGate : IAgentWakeGate
    {
        public WakeGateDecision Check(Guid agentId) => WakeGateDecision.Deny("stopped");
    }

    [Fact]
    public async Task The_pass_reads_at_most_MaxAgentsPerPass_agents()
    {
        var due = new FakeDueAgentReader(Agents(5));

        var pass = await Scheduler(due, Options(maxAgentsPerPass: 2)).RunOnceAsync(Ct);

        Assert.Equal([3], due.Limits);
        Assert.Equal(2, pass.AgentsDue);
        Assert.Equal(2, pass.TurnsStarted);
        Assert.Equal(1, pass.DueBacklog);
    }

    [Fact]
    public async Task A_guard_trip_skips_the_agent_and_starts_no_turn_for_it()
    {
        var agents = Agents(2);
        _guard.Tripped.Add(agents[0]);

        var pass = await Scheduler(new FakeDueAgentReader(agents)).RunOnceAsync(Ct);

        Assert.Equal(new AgentSchedulerPass(2, 1, 1, 0, 0, 0), pass);
        Assert.Equal(agents[1], Assert.Single(_runner.Requests).AgentId);
    }

    [Fact]
    public async Task A_tripped_agent_is_not_asked_about_again_until_the_backoff_has_passed()
    {
        var agent = Guid.CreateVersion7();
        _guard.Tripped.Add(agent);
        var scheduler = Scheduler(new FakeDueAgentReader(agent), Options(backoff: TimeSpan.FromMinutes(5)));

        await scheduler.RunOnceAsync(Ct);
        _guard.Tripped.Clear();
        _time.Advance(TimeSpan.FromMinutes(4));
        var held = await scheduler.RunOnceAsync(Ct);

        Assert.Equal(new AgentSchedulerPass(1, 0, 1, 0, 0, 0), held);
        Assert.Single(_guard.Wakes);
        Assert.Empty(_runner.Requests);

        _time.Advance(TimeSpan.FromMinutes(1));
        var woken = await scheduler.RunOnceAsync(Ct);

        Assert.Equal(new AgentSchedulerPass(1, 1, 0, 0, 0, 0), woken);
        Assert.Equal(2, _guard.Wakes.Count);
        Assert.Single(_runner.Requests);
    }

    [Fact]
    public async Task Repeated_gateway_failures_double_the_wait_up_to_the_cap_and_a_final_message_resets_it()
    {
        var agent = Guid.CreateVersion7();
        _runner.OnRun = (_, _) => Task.FromResult(TurnEndReason.GatewayFailed);
        var options = Options();
        options.FailedTurnBackoff = TimeSpan.FromSeconds(10);
        options.FailedTurnBackoffMax = TimeSpan.FromSeconds(30);
        var scheduler = Scheduler(new FakeDueAgentReader(agent), options);

        await scheduler.RunOnceAsync(Ct);
        Assert.Single(_runner.Requests);

        _time.Advance(TimeSpan.FromSeconds(9));
        await scheduler.RunOnceAsync(Ct);
        Assert.Single(_runner.Requests);

        _time.Advance(TimeSpan.FromSeconds(1));
        await scheduler.RunOnceAsync(Ct);
        Assert.Equal(2, _runner.Requests.Count);

        _time.Advance(TimeSpan.FromSeconds(19));
        await scheduler.RunOnceAsync(Ct);
        Assert.Equal(2, _runner.Requests.Count);
        _time.Advance(TimeSpan.FromSeconds(1));
        await scheduler.RunOnceAsync(Ct);
        Assert.Equal(3, _runner.Requests.Count);

        _time.Advance(TimeSpan.FromSeconds(29));
        await scheduler.RunOnceAsync(Ct);
        Assert.Equal(3, _runner.Requests.Count);
        _runner.OnRun = (_, _) => Task.FromResult(TurnEndReason.FinalMessage);
        _time.Advance(TimeSpan.FromSeconds(1));
        await scheduler.RunOnceAsync(Ct);
        Assert.Equal(4, _runner.Requests.Count);

        await scheduler.RunOnceAsync(Ct);
        Assert.Equal(5, _runner.Requests.Count);
    }

    [Fact]
    public async Task A_zero_failed_turn_backoff_wakes_again_on_the_next_pass()
    {
        var agent = Guid.CreateVersion7();
        _runner.OnRun = (_, _) => Task.FromResult(TurnEndReason.GatewayFailed);
        var options = Options();
        options.FailedTurnBackoff = TimeSpan.Zero;
        var scheduler = Scheduler(new FakeDueAgentReader(agent), options);

        await scheduler.RunOnceAsync(Ct);
        await scheduler.RunOnceAsync(Ct);

        Assert.Equal(2, _runner.Requests.Count);
    }

    [Fact]
    public async Task Backoff_for_one_agent_does_not_hold_another()
    {
        var failing = Guid.CreateVersion7();
        var healthy = Guid.CreateVersion7();
        _runner.OnRun = (r, _) => Task.FromResult(r.AgentId == failing ? TurnEndReason.GatewayFailed : TurnEndReason.FinalMessage);
        var scheduler = Scheduler(new FakeDueAgentReader(failing, healthy));

        await scheduler.RunOnceAsync(Ct);
        await scheduler.RunOnceAsync(Ct);

        Assert.Single(_runner.Requests, r => r.AgentId == failing);
        Assert.Equal(2, _runner.Requests.Count(r => r.AgentId == healthy));
    }

    [Fact]
    public async Task A_zero_backoff_asks_the_guard_on_every_pass()
    {
        var agent = Guid.CreateVersion7();
        _guard.Tripped.Add(agent);
        var scheduler = Scheduler(new FakeDueAgentReader(agent), Options(backoff: TimeSpan.Zero));

        await scheduler.RunOnceAsync(Ct);
        await scheduler.RunOnceAsync(Ct);

        Assert.Equal(2, _guard.Wakes.Count);
        Assert.Empty(_runner.Requests);
    }

    [Fact]
    public async Task An_agent_with_nothing_due_by_the_time_its_turn_starts_is_counted_as_nothing_due()
    {
        var agents = Agents(2);
        _inbox.NothingDue.Add(agents[1]);

        var pass = await Scheduler(new FakeDueAgentReader(agents)).RunOnceAsync(Ct);

        Assert.Equal(new AgentSchedulerPass(2, 1, 0, 0, 1, 0), pass);
        Assert.Equal(agents[0], Assert.Single(_runner.Requests).AgentId);
    }

    [Fact]
    public async Task A_lost_lease_is_counted_as_a_lease_skip_and_not_as_an_error()
    {
        var agents = Agents(2);
        _runner.OnRun = (request, _) =>
            Task.FromResult(request.AgentId == agents[0] ? TurnEndReason.LeaseLost : TurnEndReason.FinalMessage);

        var pass = await Scheduler(new FakeDueAgentReader(agents)).RunOnceAsync(Ct);

        Assert.Equal(new AgentSchedulerPass(2, 1, 0, 1, 0, 0), pass);
    }

    [Fact]
    public async Task One_agents_exception_is_counted_and_the_other_agents_still_run()
    {
        var agents = Agents(4);
        _runner.OnRun = (request, _) => request.AgentId == agents[1]
            ? throw new InvalidOperationException("boom")
            : Task.FromResult(TurnEndReason.FinalMessage);

        var pass = await Scheduler(new FakeDueAgentReader(agents), Options(maxConcurrentTurns: 1)).RunOnceAsync(Ct);

        Assert.Equal(new AgentSchedulerPass(4, 3, 0, 0, 0, 1), pass);
        Assert.Equal(4, _runner.Requests.Count);
    }

    [Fact]
    public async Task A_start_that_throws_backs_the_agent_off_so_it_does_not_count_a_wake_every_pass()
    {
        var agent = Guid.CreateVersion7();
        _runner.OnRun = (_, _) => throw new InvalidOperationException("worktree exists");
        var options = Options();
        options.FailedTurnBackoff = TimeSpan.FromSeconds(10);
        var scheduler = Scheduler(new FakeDueAgentReader(agent), options);

        await scheduler.RunOnceAsync(Ct);
        _time.Advance(TimeSpan.FromSeconds(2));
        var held = await scheduler.RunOnceAsync(Ct);

        Assert.Single(_runner.Requests);
        Assert.Single(_guard.Wakes);
        Assert.Equal(1, held.SkippedByGuard);

        _time.Advance(TimeSpan.FromSeconds(9));
        await scheduler.RunOnceAsync(Ct);
        Assert.Equal(2, _runner.Requests.Count);
    }

    [Fact]
    public async Task A_turn_that_fails_with_its_own_cancellation_is_an_error_and_does_not_stop_the_pass()
    {
        var agents = Agents(3);
        _runner.OnRun = (request, _) => request.AgentId == agents[0]
            ? throw new OperationCanceledException("a timeout inside the turn")
            : Task.FromResult(TurnEndReason.FinalMessage);

        var pass = await Scheduler(new FakeDueAgentReader(agents), Options(maxConcurrentTurns: 1)).RunOnceAsync(Ct);

        Assert.Equal(new AgentSchedulerPass(3, 2, 0, 0, 0, 1), pass);
    }

    [Fact]
    public async Task Running_turns_never_exceed_MaxConcurrentTurns()
    {
        _runner.OnRun = async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(30), ct);
            return TurnEndReason.FinalMessage;
        };

        var pass = await Scheduler(new FakeDueAgentReader(Agents(10)), Options(maxConcurrentTurns: 2)).RunOnceAsync(Ct);

        Assert.Equal(10, pass.TurnsStarted);
        Assert.InRange(_runner.MaxInFlight, 1, 2);
    }

    [Fact]
    public async Task A_slow_turn_holds_only_its_own_agent_and_a_later_pass_skips_it_but_wakes_the_others()
    {
        // Found by the whole-install soak: a pass returned only after its slowest turn, so one slow model call stopped every other agent's wake.
        var agents = Agents(2);
        var slow = agents[0];
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runner.OnRun = async (request, ct) =>
        {
            if (request.AgentId == slow)
            {
                slowStarted.TrySetResult();
                await release.Task.WaitAsync(ct);
            }

            return TurnEndReason.FinalMessage;
        };
        var scheduler = Scheduler(new FakeDueAgentReader(agents));

        var first = scheduler.RunOnceAsync(Ct);
        await slowStarted.Task.WaitAsync(Ct);
        var second = await scheduler.RunOnceAsync(Ct);

        // The second pass returned while the first is still held by the slow agent: it skipped that agent and ran the other one again.
        Assert.False(first.IsCompleted);
        // The running agent is left out of the look, so it is neither counted as due nor as a skipped lease.
        Assert.Equal(1, second.AgentsDue);
        Assert.Equal(1, second.TurnsStarted);
        Assert.Equal(1, second.AgentsInFlight);
        Assert.Equal(1, _runner.Requests.Count(r => r.AgentId == slow));

        release.SetResult();
        var finished = await first;
        Assert.Equal(2, finished.TurnsStarted);
    }

    [Fact]
    public async Task Slow_turns_do_not_hide_the_agents_behind_them_from_a_pass_that_is_capped_to_fewer_agents()
    {
        // Head of line (weekly audit Y6): the running agents stay due, so with a cap of 1 and the first agent running, the old look saw only that agent.
        var agents = Agents(3);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runner.OnRun = async (request, ct) =>
        {
            if (request.AgentId == agents[0])
            {
                slowStarted.TrySetResult();
                await release.Task.WaitAsync(ct);
            }

            return TurnEndReason.FinalMessage;
        };
        var scheduler = Scheduler(new FakeDueAgentReader(agents), Options(maxAgentsPerPass: 1));

        var first = scheduler.RunOnceAsync(Ct);
        await slowStarted.Task.WaitAsync(Ct);
        var second = await scheduler.RunOnceAsync(Ct);

        Assert.Equal(1, second.TurnsStarted);
        Assert.Equal(1, _runner.Requests.Count(r => r.AgentId == agents[1]));
        Assert.Equal(1, second.DueBacklog);

        release.SetResult();
        await first;
    }

    [Fact]
    public async Task The_running_turn_limit_is_shared_by_overlapping_passes()
    {
        var agents = Agents(4);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runner.OnRun = async (_, ct) =>
        {
            await release.Task.WaitAsync(ct);
            return TurnEndReason.FinalMessage;
        };
        var reader = new SequenceDueAgentReader([agents[..2], agents[2..]]);
        var scheduler = Scheduler(reader, Options(maxConcurrentTurns: 2));

        var first = scheduler.RunOnceAsync(Ct);
        while (_runner.Requests.Count < 2)
            await Task.Delay(10, Ct);
        var second = scheduler.RunOnceAsync(Ct);
        await Task.Delay(200, Ct);

        // Two turns hold both slots; the second pass is waiting for one, so no third turn has started.
        Assert.Equal(2, _runner.Requests.Count);
        Assert.Equal(2, _runner.MaxInFlight);

        release.SetResult();
        await first;
        await second;
        Assert.Equal(4, _runner.Requests.Count);
        Assert.Equal(2, _runner.MaxInFlight);
    }

    private sealed class SequenceDueAgentReader(Guid[][] passes) : IDueAgentReader
    {
        private int _next;

        public Task<IReadOnlyList<DueAgent>> PeekDueAgentsAsync(int limit, CancellationToken ct)
        {
            var ids = passes[Math.Min(Interlocked.Increment(ref _next) - 1, passes.Length - 1)];
            IReadOnlyList<DueAgent> due = [.. ids.Select(id => new DueAgent(id, 1, DateTimeOffset.UnixEpoch))];
            return Task.FromResult(due);
        }
    }

    [Fact]
    public async Task Cancelling_the_pass_cancels_the_running_turns_and_propagates()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runner.OnRun = async (_, ct) =>
        {
            running.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return TurnEndReason.FinalMessage;
        };

        var pass = Scheduler(new FakeDueAgentReader(Agents(3))).RunOnceAsync(cts.Token);
        await running.Task.WaitAsync(Ct);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pass);
    }

    [Fact]
    public async Task A_token_cancelled_before_the_pass_starts_no_turn()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Scheduler(new FakeDueAgentReader(Agents(2))).RunOnceAsync(cts.Token));
        Assert.Empty(_runner.Requests);
    }

    [Fact]
    public async Task Invalid_options_fail_the_pass()
    {
        var scheduler = Scheduler(new FakeDueAgentReader(Agents(1)), new AgentSchedulerOptions { Enabled = true, HolderPrefix = " " });

        await Assert.ThrowsAsync<ArgumentException>(() => scheduler.RunOnceAsync(Ct));
        Assert.Empty(_runner.Requests);
    }
}
