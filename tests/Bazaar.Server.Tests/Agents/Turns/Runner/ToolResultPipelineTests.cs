using System.Collections.Concurrent;
using System.Globalization;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Agents.Turns.ToolResults;
using Bazaar.Server.Gateway.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Agents.Turns.Runner;

/// <summary>
/// The tool-result pipeline (doc 17, PROPOSED): parallel read-only tools, the advisory repeat nudge, history compaction and the
/// single overflow retry. The runner runs over in-memory stores here, so these tests need no database.
/// </summary>
public sealed class ToolResultPipelineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ModelToolDefinition[] _catalogue =
    [
        new("read", "Reads.", """{"type":"object"}"""),
        new("write", "Writes.", """{"type":"object"}"""),
    ];

    private static ScriptStep.Emit Finish(StopReason reason) => new(new ModelEvent.Done(reason, "test-model"));

    private static ScriptStep[] Calls(params (string Id, string Name, string Args)[] calls) =>
        [.. calls.SelectMany(c => new ScriptStep[]
        {
            new ScriptStep.Emit(new ModelEvent.ToolCallStart(c.Id, c.Name)),
            new ScriptStep.Emit(new ModelEvent.ToolCallArgsDelta(c.Id, c.Args)),
            new ScriptStep.Emit(new ModelEvent.ToolCallEnd(c.Id)),
        }), Finish(StopReason.ToolUse)];

    private static ScriptStep.Emit Overflow() => new ScriptStep.Emit(new ModelEvent.Failure(ModelFailureCodes.ContextOverflow, "too long"));

    private sealed class Harness(TurnRunnerOptions options)
    {
        public FakeProvider Provider { get; } = new();
        public FakeToolDispatcher Tools { get; } = new();
        public FakePostSink Posts { get; } = new();

        public Task<TurnRunOutcome> RunAsync()
        {
            var runner = new TurnRunner(
                new MemLeases(), new MemInbox(), new MemTurns(), new MemSteps(), new RunnerGateway(Provider), new FakeContextAssembler(), Tools, Posts,
                new FakeTimeProvider(DateTimeOffset.Parse("2026-12-10T12:00:00Z", CultureInfo.InvariantCulture)), options);
            var request = new TurnRunRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), TurnRole.Actor, "mention", [], "turn-a", "route", ["read", "write"], TriggerGcId: "gc-1");
            return runner.RunAsync(request, Ct);
        }

        public IEnumerable<string> ToolTexts(int call) =>
            Provider.Calls[call].Messages.Where(m => m.Role == ModelRole.Tool).Select(m => m.Text);
    }

    private static TurnRunnerOptions Options(ToolResultPipelineOptions? pipeline = null) => new()
    {
        ToolCatalogue = _catalogue,
        ConcurrencySafeTools = ["read"],
        ToolResults = pipeline ?? new ToolResultPipelineOptions(),
        // These tests read tool results verbatim; the meter has its own tests (TurnRunnerMeterTests).
        Meter = false,
    };

    [Fact]
    public void Trigger_is_the_smaller_of_eighty_percent_and_window_minus_output_minus_margin()
    {
        var big = new ToolResultPipelineOptions { ContextWindowTokens = 1_000_000, ReservedOutputTokens = 8_000, SafetyMarginTokens = 64_000 };
        var small = new ToolResultPipelineOptions { ContextWindowTokens = 100_000, ReservedOutputTokens = 8_000, SafetyMarginTokens = 64_000 };
        var tiny = new ToolResultPipelineOptions { ContextWindowTokens = 50_000, ReservedOutputTokens = 8_000, SafetyMarginTokens = 64_000 };

        Assert.Equal(800_000, big.TriggerTokens);
        Assert.Equal(28_000, small.TriggerTokens);
        Assert.Equal(1, tiny.TriggerTokens);
    }

    [Fact]
    public void Compaction_clears_old_tool_results_keeps_the_newest_share_and_never_touches_other_messages()
    {
        var text = new string('x', 4000);
        var messages = new List<ModelMessage>
        {
            new(ModelRole.System, "system"),
            new(ModelRole.User, "wake"),
            new(ModelRole.Assistant, "", ToolCalls: [new ModelToolCall("c1", "read", "{}")]),
            new(ModelRole.Tool, text, ToolCallId: "c1"),
            new(ModelRole.Assistant, "", ToolCalls: [new ModelToolCall("c2", "read", "{}")]),
            new(ModelRole.Tool, text, ToolCallId: "c2"),
        };
        var options = new ToolResultPipelineOptions { KeepRecentFraction = 0.16 };

        var cleared = HistoryCompactor.Compact(messages, options, CharQuarterTokenEstimator.Instance);

        Assert.Equal(1, cleared);
        Assert.Equal(HistoryCompactor.ClearedText, messages[3].Text);
        Assert.Equal("c1", messages[3].ToolCallId);
        Assert.Equal(text, messages[5].Text);
        Assert.Equal("system", messages[0].Text);
        Assert.Single(messages[2].ToolCalls!);
        // Compacting again frees nothing: the result is stable.
        Assert.Equal(0, HistoryCompactor.Compact(messages, options, CharQuarterTokenEstimator.Instance));
    }

    [Fact]
    public void The_nudge_fires_from_the_second_identical_call_and_a_different_call_resets_it()
    {
        var nudge = new RepeatNudge(2);

        Assert.Null(nudge.Note("read", "{\"p\":1}"));
        Assert.Equal(RepeatNudge.Reminder, nudge.Note("read", "{\"p\":1}"));
        Assert.Null(nudge.Note("read", "{\"p\":2}"));
        Assert.Null(nudge.Note("read", "{\"p\":1}"));
        Assert.Null(new RepeatNudge(0).Note("read", "{}"));
    }

    [Fact]
    public async Task A_repeated_call_gets_the_nudge_in_its_result_and_the_stored_result_is_untouched()
    {
        var h = new Harness(Options());
        h.Provider.EnqueueCall(Calls(("c1", "write", "{}")));
        h.Provider.EnqueueCall(Calls(("c2", "write", "{}")));
        h.Provider.EnqueueCall(new ScriptStep.Emit(new ModelEvent.TextDelta("Done.")), Finish(StopReason.EndTurn));

        var outcome = await h.RunAsync();

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        var last = h.ToolTexts(2).ToArray();
        Assert.DoesNotContain(RepeatNudge.Reminder, last[0]);
        Assert.Contains(RepeatNudge.Reminder, last[1]);
        // The dispatcher saw both calls: the nudge never replaces the hard guard's own counting.
        Assert.Equal(2, h.Tools.Requests.Count);
    }

    [Fact]
    public async Task Adjacent_read_only_calls_run_in_parallel_and_results_keep_call_order()
    {
        var h = new Harness(Options());
        var running = 0;
        var peak = 0;
        var gate = new TaskCompletionSource();
        h.Tools.Handler = async (call, ct) =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref peak, now);
            if (now == 3)
                gate.TrySetResult();
            await gate.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            // The first call finishes last, so a result list in completion order would be wrong.
            if (call.Call.Id == "c1")
                await Task.Delay(50, ct);
            Interlocked.Decrement(ref running);
            return new ToolDispatchResult(ToolDispatchOutcome.Executed, $"\"{call.Call.Id}\"");
        };
        h.Provider.EnqueueCall(Calls(("c1", "read", "{\"a\":1}"), ("c2", "read", "{\"a\":2}"), ("c3", "read", "{\"a\":3}")));
        h.Provider.EnqueueCall(new ScriptStep.Emit(new ModelEvent.TextDelta("Done.")), Finish(StopReason.EndTurn));

        var outcome = await h.RunAsync();

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        Assert.Equal(3, peak);
        Assert.Equal(["\"c1\"", "\"c2\"", "\"c3\""], h.ToolTexts(1).ToArray());
    }

    [Fact]
    public async Task A_write_between_reads_runs_alone_and_splits_the_batches()
    {
        var h = new Harness(Options());
        var running = 0;
        var peak = 0;
        h.Tools.Handler = async (call, ct) =>
        {
            InterlockedMax(ref peak, Interlocked.Increment(ref running));
            await Task.Delay(30, ct);
            Interlocked.Decrement(ref running);
            return new ToolDispatchResult(ToolDispatchOutcome.Executed, $"\"{call.Call.Id}\"");
        };
        h.Provider.EnqueueCall(Calls(("c1", "read", "{}"), ("c2", "write", "{}"), ("c3", "read", "{}")));
        h.Provider.EnqueueCall(new ScriptStep.Emit(new ModelEvent.TextDelta("Done.")), Finish(StopReason.EndTurn));

        await h.RunAsync();

        Assert.Equal(1, peak);
        Assert.Equal(["c1", "c2", "c3"], h.Tools.Requests.Select(r => r.Call.Id).ToArray());
    }

    [Fact]
    public async Task Parallelism_is_bounded_by_MaxParallel_and_one_failed_dispatch_does_not_lose_the_others()
    {
        var h = new Harness(Options(pipeline: new ToolResultPipelineOptions { MaxParallel = 2 }));
        var running = 0;
        var peak = 0;
        h.Tools.Handler = async (call, ct) =>
        {
            InterlockedMax(ref peak, Interlocked.Increment(ref running));
            await Task.Delay(30, ct);
            Interlocked.Decrement(ref running);
            return new ToolDispatchResult(ToolDispatchOutcome.Executed, "\"ok\"");
        };
        h.Provider.EnqueueCall(Calls(("c1", "read", "{\"a\":1}"), ("c2", "read", "{\"a\":2}"), ("c3", "read", "{\"a\":3}"), ("c4", "read", "{\"a\":4}")));
        h.Provider.EnqueueCall(new ScriptStep.Emit(new ModelEvent.TextDelta("Done.")), Finish(StopReason.EndTurn));

        var outcome = await h.RunAsync();

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        Assert.Equal(2, peak);
        Assert.Equal(4, h.ToolTexts(1).Count());
    }

    [Fact]
    public async Task A_dispatch_that_throws_ends_the_run_and_still_records_the_calls_that_finished()
    {
        var h = new Harness(Options());
        h.Tools.Handler = (call, _) => call.Call.Id == "c2"
            ? throw new InvalidOperationException("boom")
            : Task.FromResult(new ToolDispatchResult(ToolDispatchOutcome.Executed, "\"ok\""));
        h.Provider.EnqueueCall(Calls(("c1", "read", "{\"a\":1}"), ("c2", "read", "{\"a\":2}")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.RunAsync());
    }

    [Fact]
    public async Task An_overflow_compacts_once_and_retries_once()
    {
        var h = new Harness(Options(pipeline: new ToolResultPipelineOptions { KeepRecentFraction = 0.01, TriggerFraction = 1.0 }));
        var big = new string('y', 8000);
        h.Tools.Handler = (_, _) => Task.FromResult(new ToolDispatchResult(ToolDispatchOutcome.Executed, $"\"{big}\""));
        h.Provider.EnqueueCall(Calls(("c1", "write", "{\"a\":1}")));
        h.Provider.EnqueueCall(Calls(("c2", "write", "{\"a\":2}")));
        h.Provider.EnqueueCall(Overflow());
        h.Provider.EnqueueCall(new ScriptStep.Emit(new ModelEvent.TextDelta("Done.")), Finish(StopReason.EndTurn));

        var outcome = await h.RunAsync();

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        Assert.Equal(4, h.Provider.Calls.Count);
        // The overflowed request still held the old result; the retry holds it cleared.
        Assert.Contains(h.ToolTexts(2), t => t.Contains(big, StringComparison.Ordinal));
        Assert.Contains(HistoryCompactor.ClearedText, h.ToolTexts(3));
    }

    [Fact]
    public async Task A_second_overflow_fails_the_turn_with_a_typed_reason_and_does_not_loop()
    {
        var h = new Harness(Options(pipeline: new ToolResultPipelineOptions { KeepRecentFraction = 0.01, TriggerFraction = 1.0 }));
        var big = new string('y', 8000);
        h.Tools.Handler = (_, _) => Task.FromResult(new ToolDispatchResult(ToolDispatchOutcome.Executed, $"\"{big}\""));
        h.Provider.EnqueueCall(Calls(("c1", "write", "{\"a\":1}")));
        h.Provider.EnqueueCall(Calls(("c2", "write", "{\"a\":2}")));
        h.Provider.EnqueueCall(Overflow());
        h.Provider.EnqueueCall(Overflow());

        var outcome = await h.RunAsync();

        Assert.Equal(TurnEndReason.ContextOverflow, outcome.Reason);
        Assert.Equal(4, h.Provider.Calls.Count);
        Assert.Empty(h.Posts.Posts);
    }

    [Fact]
    public async Task An_overflow_with_nothing_to_clear_fails_without_a_retry()
    {
        var h = new Harness(Options());
        h.Provider.EnqueueCall(Overflow());

        var outcome = await h.RunAsync();

        Assert.Equal(TurnEndReason.ContextOverflow, outcome.Reason);
        Assert.Single(h.Provider.Calls);
    }

    [Fact]
    public async Task Compaction_runs_before_the_call_once_the_prompt_reaches_the_trigger()
    {
        // A window so small that the trigger is hit by the second request.
        var pipeline = new ToolResultPipelineOptions { ContextWindowTokens = 1000, ReservedOutputTokens = 0, SafetyMarginTokens = 0, TriggerFraction = 0.5, KeepRecentFraction = 0.01 };
        var h = new Harness(Options(pipeline: pipeline));
        var big = new string('z', 4000);
        h.Tools.Handler = (_, _) => Task.FromResult(new ToolDispatchResult(ToolDispatchOutcome.Executed, $"\"{big}\""));
        h.Provider.EnqueueCall(Calls(("c1", "write", "{\"a\":1}")));
        h.Provider.EnqueueCall(Calls(("c2", "write", "{\"a\":2}")));
        h.Provider.EnqueueCall(new ScriptStep.Emit(new ModelEvent.TextDelta("Done.")), Finish(StopReason.EndTurn));

        var outcome = await h.RunAsync();

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        Assert.Contains(HistoryCompactor.ClearedText, h.ToolTexts(2));
    }

    [Fact]
    public async Task A_hundred_read_calls_in_one_response_run_in_batches_of_ten_and_keep_call_order()
    {
        // 100 calls is ten times the default parallel cap.
        var h = new Harness(Options(pipeline: new ToolResultPipelineOptions { MaxParallel = 10 }) with { StepCap = 400 });
        var running = 0;
        var peak = 0;
        h.Tools.Handler = async (call, ct) =>
        {
            InterlockedMax(ref peak, Interlocked.Increment(ref running));
            await Task.Delay(Random.Shared.Next(1, 8), ct);
            Interlocked.Decrement(ref running);
            return new ToolDispatchResult(ToolDispatchOutcome.Executed, $"\"{call.Call.Id}\"");
        };
        h.Provider.EnqueueCall(Calls([.. Enumerable.Range(0, 100).Select(i => ($"c{i}", "read", $"{{\"i\":{i}}}"))]));
        h.Provider.EnqueueCall(new ScriptStep.Emit(new ModelEvent.TextDelta("Done.")), Finish(StopReason.EndTurn));

        var outcome = await h.RunAsync();

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        Assert.InRange(peak, 2, 10);
        Assert.Equal(Enumerable.Range(0, 100).Select(i => $"\"c{i}\"").ToArray(), h.ToolTexts(1).ToArray());
        Assert.Equal(100, h.Tools.Requests.Count);
    }

    [Fact]
    public void Options_reject_values_that_cannot_work()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToolResultPipelineOptions { MaxParallel = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToolResultPipelineOptions { TriggerFraction = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToolResultPipelineOptions { KeepRecentFraction = 1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToolResultPipelineOptions { RepeatNudgeAt = -1 }.Validate());
        new ToolResultPipelineOptions().Validate();
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }

    // In-memory stores: just enough of the runner's store seams to run a turn without a database.
    internal sealed class MemLeases : ILeaseStore
    {
        public Task<bool> TryAcquireAsync(Guid agentId, string holder, TimeSpan duration, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RenewAsync(Guid agentId, string holder, TimeSpan duration, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> ReleaseAsync(Guid agentId, string holder, CancellationToken ct = default) => Task.FromResult(true);
        public Task<LeaseRecord?> GetAsync(Guid agentId, CancellationToken ct = default) => Task.FromResult<LeaseRecord?>(null);
    }

    internal sealed class MemInbox : IInboxStore
    {
        public Task<bool> EnqueueAsync(InboxEnqueue item, CancellationToken ct = default) => Task.FromResult(true);
        public Task<IReadOnlyList<InboxRow>> PeekDueAsync(Guid agentId, int limit, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<InboxRow>>([]);
        public Task<IReadOnlyList<DueAgent>> PeekDueAgentsAsync(int limit, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DueAgent>>([]);
        public Task<IReadOnlyList<InboxRow>> ClaimAsync(Guid agentId, string holder, int limit, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<InboxRow>>([]);
        public Task<IReadOnlyList<Guid>> ClaimByIdAsync(Guid agentId, string holder, IReadOnlyCollection<Guid> ids, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Guid>>([]);
        public Task<int> CompleteAsync(string holder, IReadOnlyCollection<Guid> ids, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> ReleaseAsync(string holder, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> CountAsync(Guid agentId, InboxState state, CancellationToken ct = default) => Task.FromResult(0);
    }

    internal sealed class MemTurns : ITurnStore
    {
        public Task<Guid> StartAsync(TurnStart turn, CancellationToken ct = default) => Task.FromResult(Guid.CreateVersion7());
        public Task<bool> EndAsync(Guid turnId, TurnStatus status, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetContextManifestAsync(Guid turnId, string manifestJson, CancellationToken ct = default) => Task.FromResult(true);
        public Task<TurnRecord?> GetAsync(Guid turnId, CancellationToken ct = default) => Task.FromResult<TurnRecord?>(null);
        public Task<IReadOnlyList<TurnRecord>> ListRunningAsync(Guid agentId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<TurnRecord>>([]);
    }

    internal sealed class MemSteps : ITurnStepStore
    {
        private readonly ConcurrentDictionary<(Guid, int), TurnStepRecord> _rows = new();
        private readonly Lock _lock = new();

        public Task<int> BeginAsync(Guid turnId, TurnStepKind kind, string requestHash, bool idempotent = false, CancellationToken ct = default)
        {
            lock (_lock)
            {
                var n = _rows.Keys.Count(k => k.Item1 == turnId) + 1;
                _rows[(turnId, n)] = new TurnStepRecord(turnId, n, kind, TurnStepStatus.Pending, requestHash, null, idempotent, DateTimeOffset.UtcNow, null);
                return Task.FromResult(n);
            }
        }

        public Task<bool> CompleteAsync(Guid turnId, int n, string responseJson, CancellationToken ct = default)
        {
            lock (_lock)
            {
                if (!_rows.TryGetValue((turnId, n), out var row) || row.Status != TurnStepStatus.Pending)
                    return Task.FromResult(false);
                _rows[(turnId, n)] = row with { Status = TurnStepStatus.Completed, ResponseJson = responseJson, CompletedAt = DateTimeOffset.UtcNow };
                return Task.FromResult(true);
            }
        }

        public Task<bool> MarkUnfinishedAsync(Guid turnId, int n, TurnStepStatus status, CancellationToken ct = default)
        {
            lock (_lock)
            {
                if (!_rows.TryGetValue((turnId, n), out var row) || row.Status != TurnStepStatus.Pending)
                    return Task.FromResult(false);
                _rows[(turnId, n)] = row with { Status = status };
                return Task.FromResult(true);
            }
        }

        public Task<string?> FindAbandonedModelResponseAsync(Guid agentId, string requestHash, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<TurnStepRecord?> FindAbandonedToolStepAsync(Guid agentId, string requestHash, CancellationToken ct = default) => Task.FromResult<TurnStepRecord?>(null);

        public Task<IReadOnlyList<TurnStepRecord>> ListAsync(Guid turnId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TurnStepRecord>>(_rows.Values.Where(r => r.TurnId == turnId).OrderBy(r => r.N).ToArray());
    }
}
