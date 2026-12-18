using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Start;

namespace Bazaar.Server.Tests.Agents.Turns.Start;

/// <summary>Pure tests for <see cref="TurnStarter"/>: a fake peek, depth source and runner, no PostgreSQL.</summary>
public sealed class TurnStarterTests
{
    private static readonly Guid _agent = Guid.CreateVersion7();
    private static readonly Guid _session = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InboxRow Row(string kind, Guid? gc = null, long? seq = null, string? sourceRef = null, short priority = 4) =>
        new(Guid.CreateVersion7(), kind, priority, gc, seq, sourceRef);

    private static TurnStartRequest Request(int maxItems = 5) =>
        new(_agent, _session, TurnRole.Actor, "holder-1", "route-1", ["tool.a", "tool.b"], maxItems);

    private static TurnStarter Starter(
        IDueInboxReader reader,
        IWakeChainDepthSource depths,
        ITurnRunner runner,
        int unknownRyuseiDepth = 3) =>
        new(reader, depths, runner, new TurnStarterOptions { UnknownRyuseiDepth = unknownRyuseiDepth });

    private static TurnStarter Starter(
        IDueInboxReader reader,
        IWakeChainDepthSource depths,
        ITurnRunner runner,
        IEnumerable<ITaskSessionHook> hooks) =>
        new(reader, depths, runner, new TurnStarterOptions(), hooks);

    [Fact]
    public async Task The_turn_runs_the_profile_the_owner_set_for_the_agent_and_guided_without_a_source()
    {
        var runner = new RecordingRunner([]);
        var reader = new FakeDueReader([Row("mention")]);
        var source = new FixedProfiles(id => id == _agent ? HarnessProfile.Freehand : HarnessProfile.Guided);

        await new TurnStarter(reader, new FakeDepths(_ => null), runner, new TurnStarterOptions(), profiles: source).StartAsync(Request(), Ct);
        await Starter(reader, new FakeDepths(_ => null), runner).StartAsync(Request(), Ct);

        Assert.Equal([HarnessProfile.Freehand, HarnessProfile.Guided], runner.Requests.Select(r => r.Profile));
    }

    private sealed class FixedProfiles(Func<Guid, HarnessProfile> pick) : IHarnessProfileSource
    {
        public ValueTask<HarnessProfile> GetAsync(Guid agentId, CancellationToken ct) => ValueTask.FromResult(pick(agentId));
    }

    [Fact]
    public async Task A_task_wake_starts_each_hook_once_with_the_ids_before_the_runner()
    {
        var taskId = Guid.CreateVersion7();
        var gc = Guid.CreateVersion7();
        var log = new List<string>();
        var hook = new RecordingHook("hook", log);
        var runner = new RecordingRunner(log);
        var reader = new FakeDueReader([Row("assignment", gc: gc, seq: 4, sourceRef: taskId.ToString("D"))]);

        await Starter(reader, new FakeDepths(_ => null), runner, [hook]).StartAsync(Request(), Ct);

        var start = Assert.Single(hook.Starts);
        Assert.Equal(TaskSessionKey.For(_agent, taskId), start.SessionId);
        Assert.Equal(_agent, start.AgentId);
        Assert.Equal(gc, start.GcId);
        Assert.Equal(taskId, start.TaskId);
        Assert.Null(start.RepoRef);
        Assert.Null(start.TaskSlug);
        Assert.Equal(["start:hook", "runner"], log);
    }

    [Fact]
    public async Task Two_wakes_of_one_card_share_one_session_and_the_runner_gets_it()
    {
        var taskId = Guid.CreateVersion7();
        var runner = new RecordingRunner([]);
        var first = new FakeDueReader([Row("assignment", sourceRef: $"kanban:assign:{taskId:D}:1")]);
        var second = new FakeDueReader([Row("assignment", sourceRef: $"kanban:resume:{taskId:D}:2")]);

        await Starter(first, new FakeDepths(_ => null), runner).StartAsync(Request() with { SessionId = Guid.CreateVersion7() }, Ct);
        await Starter(second, new FakeDepths(_ => null), runner).StartAsync(Request() with { SessionId = Guid.CreateVersion7() }, Ct);

        Assert.Equal(2, runner.Requests.Count);
        Assert.Equal(runner.Requests[0].SessionId, runner.Requests[1].SessionId);
        Assert.Equal(TaskSessionKey.For(_agent, taskId), runner.Requests[0].SessionId);
    }

    [Fact]
    public async Task Another_card_another_agent_or_a_wake_without_a_card_gets_a_different_session()
    {
        var cardA = Guid.CreateVersion7();
        var cardB = Guid.CreateVersion7();
        Assert.NotEqual(TaskSessionKey.For(_agent, cardA), TaskSessionKey.For(_agent, cardB));
        Assert.NotEqual(TaskSessionKey.For(_agent, cardA), TaskSessionKey.For(Guid.CreateVersion7(), cardA));

        var runner = new RecordingRunner([]);
        var wakeSession = Guid.CreateVersion7();
        var reader = new FakeDueReader([Row("mention", gc: Guid.CreateVersion7(), seq: 3)]);
        await Starter(reader, new FakeDepths(_ => null), runner).StartAsync(Request() with { SessionId = wakeSession }, Ct);

        Assert.Equal(wakeSession, Assert.Single(runner.Requests).SessionId);
    }

    [Fact]
    public async Task The_assignment_wake_key_of_the_board_names_the_card_for_the_hook()
    {
        // Doc 12, "Assignment wake": the board writes the source key kanban:assign:<task id>:<version>, not the bare id.
        var taskId = Guid.CreateVersion7();
        var hook = new RecordingHook("hook", []);
        var reader = new FakeDueReader([Row("assignment", sourceRef: $"kanban:assign:{taskId:D}:7")]);

        await Starter(reader, new FakeDepths(_ => null), new RecordingRunner([]), [hook]).StartAsync(Request(), Ct);

        Assert.Equal(taskId, Assert.Single(hook.Starts).TaskId);
    }

    [Theory]
    [InlineData("kanban:assign:not-a-guid:3")]
    [InlineData("kanban:assign::3")]
    [InlineData("kanban:other:0b6ce1d8-4f6e-4d2c-9d49-5f1b3c0a1e11:3")]
    public async Task A_source_key_that_names_no_card_starts_no_hook(string sourceRef)
    {
        var hook = new RecordingHook("hook", []);
        var reader = new FakeDueReader([Row("assignment", sourceRef: sourceRef)]);

        await Starter(reader, new FakeDepths(_ => null), new RecordingRunner([]), [hook]).StartAsync(Request(), Ct);

        Assert.Empty(hook.Starts);
    }

    [Fact]
    public async Task A_non_task_wake_calls_no_hook()
    {
        var hook = new RecordingHook("hook", []);
        var runner = new RecordingRunner([]);
        var reader = new FakeDueReader([Row("mention", sourceRef: Guid.CreateVersion7().ToString("D"))]);

        await Starter(reader, new FakeDepths(_ => null), runner, [hook]).StartAsync(Request(), Ct);

        Assert.Empty(hook.Starts);
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task An_assignment_whose_source_is_not_a_guid_is_not_a_task_wake()
    {
        var hook = new RecordingHook("hook", []);
        var reader = new FakeDueReader([Row("assignment", sourceRef: "pr-42")]);

        await Starter(reader, new FakeDepths(_ => null), new RecordingRunner([]), [hook]).StartAsync(Request(), Ct);

        Assert.Empty(hook.Starts);
    }

    [Fact]
    public async Task An_invalid_operation_from_a_start_hook_is_tolerated_and_the_turn_still_runs()
    {
        var log = new List<string>();
        var throwing = new RecordingHook("throwing", log) { StartFailure = new InvalidOperationException("worktree held") };
        var after = new RecordingHook("after", log);
        var runner = new RecordingRunner(log);
        var reader = new FakeDueReader([Row("assignment", sourceRef: Guid.CreateVersion7().ToString("D"))]);

        var result = await Starter(reader, new FakeDepths(_ => null), runner, [throwing, after]).StartAsync(Request(), Ct);

        Assert.True(result.Started);
        Assert.Equal(["start:throwing", "start:after", "runner"], log);
    }

    [Fact]
    public async Task Other_exceptions_from_a_start_hook_propagate_and_no_turn_runs()
    {
        var hook = new RecordingHook("hook", []) { StartFailure = new IOException("disk") };
        var runner = new RecordingRunner([]);
        var reader = new FakeDueReader([Row("assignment", sourceRef: Guid.CreateVersion7().ToString("D"))]);

        await Assert.ThrowsAsync<IOException>(() =>
            Starter(reader, new FakeDepths(_ => null), runner, [hook]).StartAsync(Request(), Ct));

        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task Nothing_due_calls_no_runner_and_reads_no_depth()
    {
        var reader = new FakeDueReader([]);
        var depths = new FakeDepths(_ => 2);
        var runner = new FakeRunner();

        var result = await Starter(reader, depths, runner).StartAsync(Request(), Ct);

        Assert.False(result.Started);
        Assert.Null(result.Outcome);
        Assert.Empty(result.InboxItemIds);
        Assert.Null(result.WakeReason);
        Assert.Equal(0, result.ChainDepth);
        Assert.Empty(runner.Requests);
        Assert.Empty(depths.Calls);
    }

    [Fact]
    public async Task The_wake_reason_is_the_kind_of_the_first_item()
    {
        var reader = new FakeDueReader([Row("mention"), Row("gc_digest")]);
        var runner = new FakeRunner();

        var result = await Starter(reader, new FakeDepths(_ => null), runner).StartAsync(Request(), Ct);

        Assert.Equal("mention", result.WakeReason);
        Assert.Equal("mention", Assert.Single(runner.Requests).WakeReason);
    }

    [Fact]
    public async Task The_chain_depth_is_the_largest_depth_any_item_reports()
    {
        var reader = new FakeDueReader([Row("ryusei_timer", sourceRef: "a"), Row("ryusei_ping", sourceRef: "b")]);
        var depths = new FakeDepths(sourceRef => sourceRef == "a" ? 1 : 2);
        var runner = new FakeRunner();

        var result = await Starter(reader, depths, runner).StartAsync(Request(), Ct);

        Assert.Equal(2, result.ChainDepth);
        Assert.Equal(2, Assert.Single(runner.Requests).ChainDepth);
    }

    [Fact]
    public async Task An_unreadable_ryusei_depth_uses_the_fail_closed_value()
    {
        var reader = new FakeDueReader([Row("ryusei_timer", sourceRef: "not-a-fire-id")]);
        var runner = new FakeRunner();

        var result = await Starter(reader, new FakeDepths(_ => null), runner, unknownRyuseiDepth: 3).StartAsync(Request(), Ct);

        Assert.Equal(3, result.ChainDepth);
        Assert.Equal(3, Assert.Single(runner.Requests).ChainDepth);
    }

    [Fact]
    public async Task The_fail_closed_value_is_configurable_and_still_takes_the_maximum()
    {
        var reader = new FakeDueReader([Row("ryusei_interval", sourceRef: "x"), Row("ryusei_event", sourceRef: "y")]);
        var depths = new FakeDepths(sourceRef => sourceRef == "x" ? 1 : null);
        var runner = new FakeRunner();

        var result = await Starter(reader, depths, runner, unknownRyuseiDepth: 2).StartAsync(Request(), Ct);

        Assert.Equal(2, result.ChainDepth);
    }

    [Fact]
    public async Task A_non_ryusei_item_with_no_depth_contributes_zero()
    {
        var reader = new FakeDueReader([Row("mention", sourceRef: "dm-1"), Row("ryusei_timer", sourceRef: "a")]);
        var depths = new FakeDepths(sourceRef => sourceRef == "a" ? 1 : null);
        var runner = new FakeRunner();

        var result = await Starter(reader, depths, runner).StartAsync(Request(), Ct);

        Assert.Equal(1, result.ChainDepth);
    }

    [Fact]
    public async Task Only_non_ryusei_items_with_no_depth_start_at_zero()
    {
        var reader = new FakeDueReader([Row("mention"), Row("assignment", sourceRef: "card-1")]);
        var runner = new FakeRunner();

        var result = await Starter(reader, new FakeDepths(_ => null), runner, unknownRyuseiDepth: 3).StartAsync(Request(), Ct);

        Assert.True(result.Started);
        Assert.Equal(0, result.ChainDepth);
        Assert.Equal(0, Assert.Single(runner.Requests).ChainDepth);
    }

    [Fact]
    public async Task The_trigger_gc_comes_from_the_first_gc_backed_item()
    {
        var gcA = Guid.CreateVersion7();
        var gcB = Guid.CreateVersion7();
        var reader = new FakeDueReader([Row("mention"), Row("ryusei_ping", gc: gcA, seq: 5), Row("mention", gc: gcB, seq: 9)]);
        var runner = new FakeRunner();

        await Starter(reader, new FakeDepths(_ => null), runner).StartAsync(Request(), Ct);

        var request = Assert.Single(runner.Requests);
        Assert.Equal(gcA.ToString("D"), request.TriggerGcId);
        Assert.Equal(5L, request.TriggerGcSeq);
    }

    [Fact]
    public async Task A_batch_with_no_gc_backed_item_has_no_trigger_gc()
    {
        var reader = new FakeDueReader([Row("ryusei_timer", sourceRef: "a")]);
        var runner = new FakeRunner();

        await Starter(reader, new FakeDepths(_ => 1), runner).StartAsync(Request(), Ct);

        var request = Assert.Single(runner.Requests);
        Assert.Null(request.TriggerGcId);
        Assert.Null(request.TriggerGcSeq);
    }

    [Fact]
    public async Task The_peeked_ids_and_the_request_fields_pass_through()
    {
        var rows = new[] { Row("interrupt", priority: 0), Row("mention", priority: 1), Row("gc_digest", priority: 7) };
        var reader = new FakeDueReader(rows);
        var runner = new FakeRunner();
        var ids = rows.Select(r => r.InboxItemId).ToList();

        var result = await Starter(reader, new FakeDepths(_ => null), runner).StartAsync(Request(maxItems: 5), Ct);

        Assert.Equal([(_agent, 5)], reader.Calls);
        var request = Assert.Single(runner.Requests);
        Assert.Equal(_agent, request.AgentId);
        Assert.Equal(_session, request.SessionId);
        Assert.Equal(TurnRole.Actor, request.Role);
        Assert.Equal("holder-1", request.Holder);
        Assert.Equal("route-1", request.Route);
        Assert.Equal(["tool.a", "tool.b"], request.ToolAllowlist);
        Assert.Equal(ids, request.InboxItemIds);
        Assert.Equal(ids, result.InboxItemIds);
        Assert.Equal("interrupt", result.WakeReason);
    }

    [Fact]
    public async Task The_runner_is_called_once_and_its_outcome_is_returned()
    {
        var reader = new FakeDueReader([Row("scheduled")]);
        var runner = new FakeRunner();

        var result = await Starter(reader, new FakeDepths(_ => null), runner).StartAsync(Request(), Ct);

        Assert.True(result.Started);
        Assert.Same(runner.Result, result.Outcome);
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task The_starter_claims_nothing_itself()
    {
        var reader = new FakeDueReader([Row("mention")]);

        await Starter(reader, new FakeDepths(_ => null), new FakeRunner()).StartAsync(Request(), Ct);

        // The fake reader has no claim method; the runner receives ids to claim by. Only the peek was called.
        Assert.Single(reader.Calls);
    }

    [Fact]
    public async Task A_zero_max_items_is_refused()
    {
        var starter = Starter(new FakeDueReader([]), new FakeDepths(_ => null), new FakeRunner());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => starter.StartAsync(Request(maxItems: 0), Ct));
    }

    [Fact]
    public async Task An_empty_holder_is_refused()
    {
        var starter = Starter(new FakeDueReader([]), new FakeDepths(_ => null), new FakeRunner());
        var request = Request() with { Holder = " " };

        await Assert.ThrowsAsync<ArgumentException>(() => starter.StartAsync(request, Ct));
    }

    private sealed class FakeActive(ActiveTask? task, Exception? failure = null) : IActiveTaskSource
    {
        public Task<ActiveTask?> ActiveTaskAsync(Guid agentId, CancellationToken cancellationToken) =>
            failure is null ? Task.FromResult(task) : Task.FromException<ActiveTask?>(failure);
    }

    [Fact]
    public async Task A_wake_that_is_not_about_a_card_still_starts_the_task_session_of_the_card_the_agent_holds()
    {
        // Found in the real-model loop evaluation: a digest or wrap-up wake of the card's owner had no worktree, so every coding tool said no_worktree.
        var taskId = Guid.CreateVersion7();
        var gc = Guid.CreateVersion7();
        var hook = new RecordingHook("hook", []);
        var reader = new FakeDueReader([Row("gc_digest", gc: Guid.CreateVersion7(), seq: 9)]);
        var starter = new TurnStarter(reader, new FakeDepths(_ => null), new RecordingRunner([]), new TurnStarterOptions(), [hook], new FakeActive(new ActiveTask(taskId, gc)));

        await starter.StartAsync(Request(), Ct);

        var start = Assert.Single(hook.Starts);
        Assert.Equal(taskId, start.TaskId);
        Assert.Equal(gc, start.GcId);
        Assert.Equal(TaskSessionKey.For(_agent, taskId), start.SessionId);
    }

    [Fact]
    public async Task No_held_card_or_a_failing_source_or_hook_never_stops_the_turn()
    {
        var log = new List<string>();
        var reader = new FakeDueReader([Row("gc_digest", gc: Guid.CreateVersion7(), seq: 9)]);

        var none = new RecordingHook("none", log);
        await new TurnStarter(reader, new FakeDepths(_ => null), new RecordingRunner(log), new TurnStarterOptions(), [none], new FakeActive(null)).StartAsync(Request(), Ct);
        Assert.Empty(none.Starts);

        var brokenSource = new RecordingHook("broken-source", log);
        await new TurnStarter(reader, new FakeDepths(_ => null), new RecordingRunner(log), new TurnStarterOptions(), [brokenSource], new FakeActive(null, new IOException("db"))).StartAsync(Request(), Ct);
        Assert.Empty(brokenSource.Starts);

        var brokenHook = new RecordingHook("broken-hook", log) { StartFailure = new IOException("disk") };
        var result = await new TurnStarter(reader, new FakeDepths(_ => null), new RecordingRunner(log), new TurnStarterOptions(), [brokenHook], new FakeActive(new ActiveTask(Guid.CreateVersion7(), null))).StartAsync(Request(), Ct);
        Assert.True(result.Started);
    }

    [Fact]
    public async Task A_card_wake_does_not_start_a_second_session_for_the_held_card()
    {
        var taskId = Guid.CreateVersion7();
        var hook = new RecordingHook("hook", []);
        var reader = new FakeDueReader([Row("assignment", sourceRef: $"kanban:assign:{taskId:D}:3")]);
        var starter = new TurnStarter(reader, new FakeDepths(_ => null), new RecordingRunner([]), new TurnStarterOptions(), [hook], new FakeActive(new ActiveTask(Guid.CreateVersion7(), null)));

        await starter.StartAsync(Request(), Ct);

        Assert.Equal(taskId, Assert.Single(hook.Starts).TaskId);
    }

    /// <summary>Records start and end calls into a shared log, and can fail on start.</summary>
    private sealed class RecordingHook(string name, List<string> log) : ITaskSessionHook
    {
        public List<TaskSessionStart> Starts { get; } = [];

        public Exception? StartFailure { get; init; }

        public Task StartAsync(TaskSessionStart start, CancellationToken cancellationToken)
        {
            Starts.Add(start);
            log.Add($"start:{name}");
            return StartFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
        }

        public Task EndAsync(Guid sessionId, CancellationToken cancellationToken)
        {
            log.Add($"end:{name}");
            return Task.CompletedTask;
        }
    }

    /// <summary>Logs "runner" when it runs, and records requests.</summary>
    private sealed class RecordingRunner(List<string> log) : ITurnRunner
    {
        public List<TurnRunRequest> Requests { get; } = [];

        public Task<TurnRunOutcome> RunAsync(TurnRunRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            log.Add("runner");
            return Task.FromResult(new TurnRunOutcome(Guid.CreateVersion7(), TurnEndReason.FinalMessage, "done", 1));
        }
    }

    /// <summary>Returns a fixed batch and records the limit it was asked for.</summary>
    private sealed class FakeDueReader(IReadOnlyList<InboxRow> rows) : IDueInboxReader
    {
        public List<(Guid AgentId, int Limit)> Calls { get; } = [];

        public Task<IReadOnlyList<InboxRow>> PeekDueAsync(Guid agentId, int limit, CancellationToken ct)
        {
            Calls.Add((agentId, limit));
            return Task.FromResult(rows);
        }
    }

    /// <summary>Answers from a function and records every question.</summary>
    private sealed class FakeDepths(Func<string?, int?> answer) : IWakeChainDepthSource
    {
        public List<(string Kind, string? SourceRef)> Calls { get; } = [];

        public Task<int?> ChainDepthAsync(string inboxKind, string? sourceRef, CancellationToken ct)
        {
            Calls.Add((inboxKind, sourceRef));
            return Task.FromResult(answer(sourceRef));
        }
    }

    /// <summary>Records every request and answers with one fixed outcome.</summary>
    private sealed class FakeRunner : ITurnRunner
    {
        public TurnRunOutcome Result { get; } = new(Guid.CreateVersion7(), TurnEndReason.FinalMessage, "done", 1);

        public List<TurnRunRequest> Requests { get; } = [];

        public Task<TurnRunOutcome> RunAsync(TurnRunRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Result);
        }
    }
}
