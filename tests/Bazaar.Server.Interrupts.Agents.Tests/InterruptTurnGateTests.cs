using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Interrupts.Postgres;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Interrupts.Agents.Tests;

/// <summary>The interrupt gate over the real Postgres stack, resume store and observers, with a fake resumer standing in for the runner (doc 24 section 3).</summary>
public sealed class InterruptTurnGateTests(InterruptAgentsDb db) : IClassFixture<InterruptAgentsDb>
{
    private static readonly Guid _author = Guid.Parse("0f0e0d0c-0b0a-0908-0706-050403020100");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private sealed class Rig
    {
        public required InterruptStackService Stack { get; init; }
        public required InterruptResumeStore Store { get; init; }
        public required FakeResumer Resumer { get; init; }
        public required FakeTurns Turns { get; init; }
        public required CapturingGcWriter Gc { get; init; }

        public InterruptTurnGate NewGate() => new(Stack, Store, () => Resumer, Turns);
    }

    private Rig NewRig()
    {
        var gc = new CapturingGcWriter();
        var stack = new InterruptStackService(db.DataSource, new PlainCipher(), new FakeOwner(), new FakeTimeProvider(), [new InterruptGcAnnouncer(gc)]);
        return new Rig { Stack = stack, Store = new InterruptResumeStore(db.DataSource, stack), Resumer = new FakeResumer(), Turns = new FakeTurns(), Gc = gc };
    }

    private static TurnRunRequest Request(Guid agent, params string[] interruptRefs) =>
        new(agent, Guid.CreateVersion7(), TurnRole.Actor, "mention", [], "holder-1", "route", ["lookup"], TriggerGcId: "gc-1",
            InboxRefs: [.. interruptRefs.Select(r => new InboxItemRef("interrupt", r, null, null))]);

    private static string Ref(Guid frame) => $"interrupt:{frame:D}";

    [Fact]
    public async Task A_pushed_frame_suspends_a_running_turn_and_the_end_of_the_interrupt_turn_pops_and_resumes_it()
    {
        SkipWithoutDatabase();
        var rig = NewRig();
        var gate = rig.NewGate();
        var agent = Guid.CreateVersion7();
        var running = Request(agent);
        var turn = Guid.CreateVersion7();
        Assert.Null(await gate.PollAsync(running, turn, Ct));

        var frame = await rig.Stack.PushAsync(agent, _author, InterruptSource.Owner, "Stop and review", Guid.CreateVersion7(), ct: Ct);
        var signal = await gate.PollAsync(running, turn, Ct);
        Assert.Equal(frame.Id, signal!.FrameId);
        Assert.True(await gate.SuspendAsync(running, turn, signal, Ct));

        // The frame is claimed: another poll, even by the same turn, finds nothing pending, and a second claim is refused.
        Assert.Null(await gate.PollAsync(running, turn, Ct));
        Assert.False(await gate.SuspendAsync(running, Guid.CreateVersion7(), signal, Ct));
        Assert.Empty(rig.Resumer.Resumed);

        // The interrupt turn serves the frame: it never suspends for it, and a failed end leaves the frame alone.
        var interruptTurn = Request(agent, Ref(frame.Id));
        Assert.Null(await gate.PollAsync(interruptTurn, Guid.CreateVersion7(), Ct));
        await gate.EndedAsync(interruptTurn, new TurnRunOutcome(Guid.CreateVersion7(), TurnEndReason.GatewayFailed, null, 1), Ct);
        Assert.Single(await rig.Stack.GetStackAsync(agent, Ct));
        Assert.Empty(rig.Resumer.Resumed);

        await gate.EndedAsync(interruptTurn, new TurnRunOutcome(Guid.CreateVersion7(), TurnEndReason.FinalMessage, "done", 2), Ct);

        Assert.Empty(await rig.Stack.GetStackAsync(agent, Ct));
        var (resumedTurn, resumedRequest) = Assert.Single(rig.Resumer.Resumed);
        Assert.Equal(turn, resumedTurn);
        Assert.Equal(running, resumedRequest with { }, new TurnRequestComparer());
        Assert.Empty(await rig.Store.ListDueAsync(agent, Ct));
    }

    [Fact]
    public async Task A_third_push_is_refused_and_announced_and_the_nested_turns_resume_in_order()
    {
        SkipWithoutDatabase();
        var rig = NewRig();
        var gate = rig.NewGate();
        var agent = Guid.CreateVersion7();
        var gc = Guid.CreateVersion7();

        // T0 runs, owner pushes F1; T0 suspends. Turn T1 serves F1; the system pushes F2; T1 suspends. A third push is refused.
        var t0 = Guid.CreateVersion7();
        var request0 = Request(agent);
        var f1 = await rig.Stack.PushAsync(agent, _author, InterruptSource.Owner, "First", gc, ct: Ct);
        await gate.SuspendAsync(request0, t0, (await gate.PollAsync(request0, t0, Ct))!, Ct);
        var t1 = Guid.CreateVersion7();
        var request1 = Request(agent, Ref(f1.Id));
        var f2 = await rig.Stack.PushAsync(agent, _author, InterruptSource.Owner, "Second", gc, ct: Ct);
        Assert.Equal(f2.Id, (await gate.PollAsync(request1, t1, Ct))!.FrameId);
        await gate.SuspendAsync(request1, t1, new TurnInterruptSignal(f2.Id), Ct);
        await Assert.ThrowsAsync<InterruptDepthExceededException>(() => rig.Stack.PushAsync(agent, _author, InterruptSource.Owner, "Third", gc, ct: Ct));
        Assert.Equal(2, (await rig.Stack.GetStackAsync(agent, Ct)).Count);
        Assert.Contains(rig.Gc.Appended, a => a.PayloadJson!.Contains("interrupt.refused", StringComparison.Ordinal));

        // T2 serves F2 and finishes: F2 pops, F1 is active again, and T1 resumes (not T0).
        await gate.EndedAsync(Request(agent, Ref(f2.Id)), new TurnRunOutcome(Guid.CreateVersion7(), TurnEndReason.FinalMessage, null, 1), Ct);
        Assert.Equal(t1, Assert.Single(rig.Resumer.Resumed).TurnId);
        Assert.Equal(InterruptFrameState.Active, Assert.Single(await rig.Stack.GetStackAsync(agent, Ct)).State);

        // T1, resumed, finishes F1: F1 pops and T0 resumes.
        await gate.EndedAsync(request1, new TurnRunOutcome(t1, TurnEndReason.FinalMessage, null, 1), Ct);
        Assert.Equal([t1, t0], rig.Resumer.Resumed.Select(r => r.TurnId).ToArray());
        Assert.Empty(await rig.Stack.GetStackAsync(agent, Ct));
    }

    [Fact]
    public async Task A_crash_between_the_pop_and_the_resume_is_recovered_by_the_sweep()
    {
        SkipWithoutDatabase();
        var rig = NewRig();
        var agent = Guid.CreateVersion7();
        var turn = Guid.CreateVersion7();
        var request = Request(agent);
        var frame = await rig.Stack.PushAsync(agent, _author, InterruptSource.Owner, "Now", Guid.CreateVersion7(), ct: Ct);
        await rig.NewGate().SuspendAsync(request, turn, new TurnInterruptSignal(frame.Id), Ct);

        // The frame pops, then the host dies before the resume (here: nobody calls EndedAsync).
        await rig.Stack.PopAsync(agent, frame.Id, Ct);
        Assert.Empty(rig.Resumer.Resumed);
        Assert.Equal(frame.Id, Assert.Single(await rig.Store.ListDueAsync(agent, Ct)).FrameId);

        // A restarted host builds a new gate; the sweep finds the row and resumes the turn once.
        var restarted = rig.NewGate();
        Assert.Equal(1, await restarted.ResumeDueAsync(agent, Ct));
        Assert.Equal(turn, Assert.Single(rig.Resumer.Resumed).TurnId);
        Assert.Equal(0, await restarted.ResumeDueAsync(agent, Ct));
        Assert.Single(rig.Resumer.Resumed);
    }

    [Fact]
    public async Task A_crash_between_the_suspend_and_the_resume_keeps_the_frame_claimed_and_the_turn_resumes_when_it_pops()
    {
        SkipWithoutDatabase();
        var rig = NewRig();
        var agent = Guid.CreateVersion7();
        var turn = Guid.CreateVersion7();
        var frame = await rig.Stack.PushAsync(agent, _author, InterruptSource.Owner, "Now", Guid.CreateVersion7(), ct: Ct);
        await rig.NewGate().SuspendAsync(Request(agent), turn, new TurnInterruptSignal(frame.Id), Ct);

        // A new host sees the same state from the table: the frame is active and claimed, nothing is due yet.
        var restarted = rig.NewGate();
        Assert.Null(await restarted.PollAsync(Request(agent), Guid.CreateVersion7(), Ct));
        Assert.Equal(0, await restarted.ResumeDueAsync(agent, Ct));

        // The owner pops it through the route (no turn ended); the sweep then resumes the suspended turn.
        await rig.Stack.PopAsync(agent, frame.Id, Ct);
        Assert.Equal(1, await restarted.ResumeDueAsync(null, Ct));
        Assert.Equal(turn, Assert.Single(rig.Resumer.Resumed).TurnId);
    }

    [Fact]
    public async Task A_busy_lease_leaves_the_row_for_the_next_sweep_and_a_finished_turn_is_settled()
    {
        SkipWithoutDatabase();
        var rig = NewRig();
        var gate = rig.NewGate();
        var agent = Guid.CreateVersion7();
        var turn = Guid.CreateVersion7();
        var frame = await rig.Stack.PushAsync(agent, _author, InterruptSource.Owner, "Now", Guid.CreateVersion7(), ct: Ct);
        await gate.SuspendAsync(Request(agent), turn, new TurnInterruptSignal(frame.Id), Ct);
        await rig.Stack.PopAsync(agent, frame.Id, Ct);

        rig.Resumer.Result = TurnEndReason.LeaseLost;
        Assert.Equal(0, await gate.ResumeDueAsync(agent, Ct));
        Assert.Single(await rig.Store.ListDueAsync(agent, Ct));

        rig.Resumer.Throw = new InvalidOperationException("db down");
        Assert.Equal(0, await gate.ResumeDueAsync(agent, Ct));
        Assert.Single(await rig.Store.ListDueAsync(agent, Ct));

        rig.Resumer.Throw = null;
        rig.Turns.Status = TurnStatus.Completed;
        Assert.Equal(0, await gate.ResumeDueAsync(agent, Ct));
        Assert.Empty(await rig.Store.ListDueAsync(agent, Ct));
    }

    [Fact]
    public async Task The_gc_lines_carry_ids_and_never_the_reason()
    {
        SkipWithoutDatabase();
        var rig = NewRig();
        var agent = Guid.CreateVersion7();
        var gc = Guid.CreateVersion7();

        var frame = await rig.Stack.PushAsync(agent, _author, InterruptSource.Owner, "A secret reason", gc, emergency: true, ct: Ct);
        await rig.Stack.PopAsync(agent, frame.Id, Ct);

        Assert.Equal(["interrupt.pushed", "interrupt.popped"], rig.Gc.Appended.Select(a => System.Text.Json.JsonElement.Parse(a.PayloadJson!).GetProperty("kind").GetString()!).ToArray());
        Assert.All(rig.Gc.Appended, a =>
        {
            Assert.Equal(gc, a.GcId);
            Assert.DoesNotContain("secret", a.PayloadJson!, StringComparison.Ordinal);
            Assert.Contains(frame.Id.ToString("D"), a.PayloadJson!, StringComparison.Ordinal);
        });
        Assert.Contains("\"emergency\":true", rig.Gc.Appended[0].PayloadJson!, StringComparison.Ordinal);
    }

    /// <summary>Compares the stored request after its JSON round trip (lists compare by content).</summary>
    private sealed class TurnRequestComparer : IEqualityComparer<TurnRunRequest>
    {
        public bool Equals(TurnRunRequest? x, TurnRunRequest? y) =>
            x is not null && y is not null
            && (x.AgentId, x.SessionId, x.Role, x.WakeReason, x.Holder, x.Route, x.TriggerGcId) == (y.AgentId, y.SessionId, y.Role, y.WakeReason, y.Holder, y.Route, y.TriggerGcId)
            && x.ToolAllowlist.SequenceEqual(y.ToolAllowlist);

        public int GetHashCode(TurnRunRequest obj) => obj.AgentId.GetHashCode();
    }
}
