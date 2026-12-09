using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;

namespace Bazaar.Testing.Kit.StatelessResume;

/// <summary>
/// The stateless-resume conformance suite (doc 06, "Stateless-resume conformance"). A store's test class inherits it and supplies
/// <see cref="CreateStoresAsync"/>. For a scripted turn of five steps (model, tool, tool, model, post) it kills the runner at every step
/// boundary, once per boundary, then lets a fresh runner resume the turn through <see cref="ITurnResumer"/> and checks the result.
/// </summary>
/// <remarks>
/// A kill at a boundary leaves the store as a real kill would: the turn running, the step pending, the lease and the inbox claim
/// still held. Before the fresh runner starts, the dead holder's lease and claim are released, which is what lease recovery does
/// when the lease expires; the runner itself then settles the pending step by the restart rule.
/// <para>
/// The restart rule has one case where the transcript cannot equal the uninterrupted one, and the suite asserts the rule instead: a
/// non-idempotent tool that was in flight (killed after its row was begun, or after it ran and before it was completed) is recorded
/// <c>unknown</c>, never run again, and the model is told. Every other boundary reaches an identical final transcript.
/// </para>
/// </remarks>
public abstract class StatelessResumeConformance
{
    /// <summary>Boundaries of the scripted turn: five steps, four boundaries each. A change here means the script or the runner changed.</summary>
    public const int BoundaryCount = 20;

    /// <summary>Creates a fresh, empty store set for one test.</summary>
    protected abstract Task<IAgentStoreSet> CreateStoresAsync();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The boundary indexes the kill theory runs over.</summary>
    public static TheoryData<int> Boundaries()
    {
        var data = new TheoryData<int>();
        for (var k = 0; k < BoundaryCount; k++)
            data.Add(k);
        return data;
    }

    [Fact]
    public async Task The_uninterrupted_turn_reaches_every_boundary_and_finishes()
    {
        var rig = await ScriptedTurnRig.CreateAsync(await CreateStoresAsync(), Ct);
        var seen = new BoundaryFaultInjector();

        var outcome = await rig.NewRunner(seen).RunAsync(rig.Request("runner-a"), Ct);

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        Assert.Equal(BoundaryCount, seen.Seen.Count);
        // Four boundaries per step, in order: before begin, after begin, before complete, after complete.
        Assert.Equal(
            Enumerable.Repeat(new[] { TurnBoundaryPoint.BeforeBegin, TurnBoundaryPoint.AfterBegin, TurnBoundaryPoint.BeforeComplete, TurnBoundaryPoint.AfterComplete }, 5).SelectMany(x => x),
            seen.Seen.Select(b => b.Point));
        Assert.Equal(
            [TurnStepKind.Model, TurnStepKind.Tool, TurnStepKind.Tool, TurnStepKind.Model, TurnStepKind.Post],
            seen.Seen.Where(b => b.Point == TurnBoundaryPoint.BeforeBegin).Select(b => b.Kind));
        Assert.Equal(1, rig.Tools.RunsOf(ScriptedTurnRig.Lookup));
        Assert.Equal(1, rig.Tools.RunsOf(ScriptedTurnRig.Send));
        Assert.Equal([ScriptedTurnRig.FinalText], rig.Posts.Distinct);
    }

    [Theory]
    [MemberData(nameof(Boundaries))]
    public async Task A_fresh_runner_resumes_a_turn_killed_at_any_step_boundary(int k)
    {
        var stores = await CreateStoresAsync();

        // The uninterrupted run is the baseline: same script, own agent.
        var baselineRig = await ScriptedTurnRig.CreateAsync(stores, Ct);
        var baselineOutcome = await baselineRig.NewRunner().RunAsync(baselineRig.Request("runner-a"), Ct);
        Assert.Equal(TurnEndReason.FinalMessage, baselineOutcome.Reason);
        var baseline = await baselineRig.TranscriptAsync(baselineOutcome.TurnId, Ct);

        // Kill the first runner at boundary k.
        var rig = await ScriptedTurnRig.CreateAsync(stores, Ct);
        var killer = new BoundaryFaultInjector(killAt: k);
        var request = rig.Request("runner-a");
        await Assert.ThrowsAsync<TurnProcessKilledException>(() => rig.NewRunner(killer).RunAsync(request, Ct));
        var boundary = killer.Killed ?? throw new InvalidOperationException($"Boundary {k} was not reached.");

        // The store looks as after a real kill: the turn still running, the lease and the claim still held, nothing settled.
        var turnId = boundary.TurnId;
        Assert.Equal(TurnStatus.Running, (await stores.Turns.GetAsync(turnId, Ct))!.Status);
        Assert.Equal("runner-a", (await stores.Leases.GetAsync(rig.AgentId, Ct))?.Holder);
        Assert.Equal(1, await stores.Inbox.CountAsync(rig.AgentId, InboxState.Claimed, Ct));
        Assert.True((await stores.Steps.ListAsync(turnId, Ct)).Count(s => s.Status == TurnStepStatus.Pending) <= 1);
        var runsBeforeLookup = rig.Tools.RunsOf(ScriptedTurnRig.Lookup);
        var runsBeforeSend = rig.Tools.RunsOf(ScriptedTurnRig.Send);
        var completedBefore = await stores.Steps.ListAsync(turnId, Ct);
        var lookupDone = completedBefore.Any(s => s is { Kind: TurnStepKind.Tool, Status: TurnStepStatus.Completed } && s.ResponseJson!.Contains("c1", StringComparison.Ordinal));
        var sendDone = completedBefore.Any(s => s is { Kind: TurnStepKind.Tool, Status: TurnStepStatus.Completed } && s.ResponseJson!.Contains("c2", StringComparison.Ordinal));

        // What lease recovery does once the dead holder's lease has expired.
        Assert.True(await stores.Leases.ReleaseAsync(rig.AgentId, "runner-a", Ct));
        Assert.Equal(1, await stores.Inbox.ReleaseAsync("runner-a", Ct));

        // A fresh runner, with no memory of the first, resumes the turn.
        var resumed = await rig.NewRunner().ResumeAsync(turnId, rig.Request("runner-b"), Ct);

        Assert.Equal(TurnEndReason.FinalMessage, resumed.Reason);
        Assert.Equal(turnId, resumed.TurnId);
        Assert.Equal(TurnStatus.Completed, (await stores.Turns.GetAsync(turnId, Ct))!.Status);
        Assert.Null(await stores.Leases.GetAsync(rig.AgentId, Ct));
        Assert.Equal(1, await stores.Inbox.CountAsync(rig.AgentId, InboxState.Done, Ct));
        Assert.Equal(0, await stores.Inbox.CountAsync(rig.AgentId, InboxState.Pending, Ct));
        Assert.Equal([ScriptedTurnRig.FinalText], rig.Posts.Distinct);
        Assert.DoesNotContain(await stores.Steps.ListAsync(turnId, Ct), s => s.Status == TurnStepStatus.Pending);

        // A completed tool call is never run again, idempotent or not. A call in flight is run again only if it is idempotent.
        var lookupRuns = rig.Tools.RunsOf(ScriptedTurnRig.Lookup);
        var sendRuns = rig.Tools.RunsOf(ScriptedTurnRig.Send);
        Assert.True(sendRuns <= 1, $"The non-idempotent send ran {sendRuns} times after a kill at boundary {k} ({boundary.Kind} {boundary.Point}).");
        if (sendDone)
            Assert.Equal(runsBeforeSend, sendRuns);
        if (lookupDone)
            Assert.Equal(runsBeforeLookup, lookupRuns);
        Assert.InRange(lookupRuns, 1, 2);

        var transcript = await rig.TranscriptAsync(turnId, Ct);
        var inFlightNonIdempotent = boundary is { Kind: TurnStepKind.Tool, Idempotent: false, Point: TurnBoundaryPoint.AfterBegin or TurnBoundaryPoint.BeforeComplete };
        if (!inFlightNonIdempotent)
        {
            // The rule that matters: a fresh runner reaches the identical final transcript.
            Assert.Equal(baseline, transcript);
            return;
        }

        // The restart rule for a non-idempotent call in flight: unknown, not run again, and the model is told.
        var steps = await stores.Steps.ListAsync(turnId, Ct);
        Assert.Contains(steps, s => s is { Kind: TurnStepKind.Tool, Status: TurnStepStatus.Unknown, Idempotent: false });
        Assert.Equal(boundary.Point == TurnBoundaryPoint.BeforeComplete ? 1 : 0, sendRuns);
        Assert.Contains(
            rig.Gateway.Requests[^1].Messages,
            m => m.Role == Bazaar.Contracts.Gateway.ModelRole.Tool && m.ToolCallId == "c2" && m.Text.Contains("in flight", StringComparison.Ordinal));
        Assert.Equal(baseline.Count - 1, transcript.Count);
        Assert.Equal(baseline[0], transcript[0]);
        Assert.Equal(baseline[^1], transcript[^1]);
    }

    [Fact]
    public async Task A_turn_that_cannot_be_resumed_is_noticed_with_the_unfinished_at_resume_reason()
    {
        var stores = await CreateStoresAsync();
        var rig = await ScriptedTurnRig.CreateAsync(stores, Ct);
        var killer = new BoundaryFaultInjector(killAt: 5);
        await Assert.ThrowsAsync<TurnProcessKilledException>(() => rig.NewRunner(killer).RunAsync(rig.Request("runner-a"), Ct));
        var turnId = killer.Killed!.TurnId;
        Assert.True(await stores.Leases.ReleaseAsync(rig.AgentId, "runner-a", Ct));
        Assert.Equal(1, await stores.Inbox.ReleaseAsync("runner-a", Ct));
        // Lease recovery gave the turn up: it is no longer running, so it cannot be resumed.
        Assert.True(await stores.Turns.EndAsync(turnId, TurnStatus.Abandoned, Ct));
        var notices = new RecordingNoticeSink();

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.NewRunner(notices: notices).ResumeAsync(turnId, rig.Request("runner-b") with { TriggerGcId = "gc-task" }, Ct));

        var notice = Assert.Single(notices.Notices);
        Assert.Equal("unfinished_at_resume", notice.Reason);
        Assert.Equal(TurnNoticeReasons.UnfinishedAtResume, notice.Reason);
        Assert.Equal((rig.AgentId, turnId, "gc-task"), (notice.AgentId, notice.TurnId, notice.GcId));
    }

    [Fact]
    public async Task A_turn_that_can_be_resumed_raises_no_notice()
    {
        var stores = await CreateStoresAsync();
        var rig = await ScriptedTurnRig.CreateAsync(stores, Ct);
        var killer = new BoundaryFaultInjector(killAt: 5);
        await Assert.ThrowsAsync<TurnProcessKilledException>(() => rig.NewRunner(killer).RunAsync(rig.Request("runner-a"), Ct));
        Assert.True(await stores.Leases.ReleaseAsync(rig.AgentId, "runner-a", Ct));
        Assert.Equal(1, await stores.Inbox.ReleaseAsync("runner-a", Ct));
        var notices = new RecordingNoticeSink();

        var outcome = await rig.NewRunner(notices: notices).ResumeAsync(killer.Killed!.TurnId, rig.Request("runner-b"), Ct);

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        Assert.Empty(notices.Notices);
    }

    [Fact]
    public async Task A_runner_with_no_fault_injector_runs_as_one_with_a_recording_injector()
    {
        var stores = await CreateStoresAsync();
        var plain = await ScriptedTurnRig.CreateAsync(stores, Ct);
        var observed = await ScriptedTurnRig.CreateAsync(stores, Ct);

        var a = await plain.NewRunner().RunAsync(plain.Request("runner-a"), Ct);
        var b = await observed.NewRunner(new BoundaryFaultInjector()).RunAsync(observed.Request("runner-a"), Ct);

        Assert.Equal((a.Reason, a.StepCount, a.Summary), (b.Reason, b.StepCount, b.Summary));
        Assert.Equal(await plain.TranscriptAsync(a.TurnId, Ct), await observed.TranscriptAsync(b.TurnId, Ct));
    }

    private sealed class RecordingNoticeSink : ITurnNoticeSink
    {
        public List<TurnNotice> Notices { get; } = [];

        public Task NoticeAsync(TurnNotice notice, CancellationToken cancellationToken)
        {
            Notices.Add(notice);
            return Task.CompletedTask;
        }
    }
}
