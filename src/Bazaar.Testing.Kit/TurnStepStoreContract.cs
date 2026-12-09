using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;

namespace Bazaar.Testing.Kit;

/// <summary>
/// The contract every turn-step store (the transcript) must pass (doc 06, "Stateless-resume conformance"). A store's test class
/// inherits this and supplies <see cref="CreateStoresAsync"/>; the kit runs the same facts against the in-memory store and the
/// Postgres store.
/// </summary>
/// <remarks>
/// What is covered is what exists today: steps numbered per turn, completion once only, steps kept apart per turn (a subagent's
/// turn is a separate turn with a parent link), and the abandoned-turn lookups the restart rule uses. Two parts of the proposed
/// contract have no implementation to test: entries are keyed by <c>(turn, n)</c> and a repeated begin appends a new step (there is
/// no entry id to be idempotent by), and the schema restricts deletion of a turn (<c>ON DELETE RESTRICT</c>), so there is no cascade
/// from a parent turn to its subagent turns. See the PR notes.
/// </remarks>
public abstract class TurnStepStoreContract
{
    private const string _model = "model-hash";

    /// <summary>Creates a fresh, empty store set for one test.</summary>
    protected abstract Task<IAgentStoreSet> CreateStoresAsync();

    /// <summary>The test's cancellation token.</summary>
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TurnStart Start(Guid agent, Guid? parent = null, int depth = 0) =>
        new(agent, Guid.CreateVersion7(), TurnRole.Actor, "mention", parent, depth);

    [Fact]
    public async Task Steps_are_numbered_from_one_per_turn_and_start_pending()
    {
        var s = await CreateStoresAsync();
        var agent = await s.NewAgentAsync(Ct);
        var turn = await s.Turns.StartAsync(Start(agent), Ct);

        var first = await s.Steps.BeginAsync(turn, TurnStepKind.Model, _model, ct: Ct);
        var second = await s.Steps.BeginAsync(turn, TurnStepKind.Tool, "tool-hash", idempotent: true, Ct);

        Assert.Equal([1, 2], [first, second]);
        var listed = await s.Steps.ListAsync(turn, Ct);
        Assert.Equal([1, 2], listed.Select(x => x.N));
        Assert.All(listed, x => Assert.Equal(TurnStepStatus.Pending, x.Status));
        Assert.All(listed, x => Assert.Null(x.ResponseJson));
        Assert.Equal([false, true], listed.Select(x => x.Idempotent));
        Assert.Equal([TurnStepKind.Model, TurnStepKind.Tool], listed.Select(x => x.Kind));
    }

    [Fact]
    public async Task A_step_completes_once_and_keeps_its_response()
    {
        var s = await CreateStoresAsync();
        var turn = await s.Turns.StartAsync(Start(await s.NewAgentAsync(Ct)), Ct);
        var n = await s.Steps.BeginAsync(turn, TurnStepKind.Model, _model, ct: Ct);

        Assert.True(await s.Steps.CompleteAsync(turn, n, """{"text":"first"}""", Ct));
        // A repeated completion (a replayed write) changes nothing and says so.
        Assert.False(await s.Steps.CompleteAsync(turn, n, """{"text":"second"}""", Ct));

        var step = Assert.Single(await s.Steps.ListAsync(turn, Ct));
        Assert.Equal(TurnStepStatus.Completed, step.Status);
        Assert.NotNull(step.CompletedAt);
        Assert.Contains("first", step.ResponseJson, StringComparison.Ordinal);
        Assert.DoesNotContain("second", step.ResponseJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_a_pending_step_can_be_marked_unfinished_and_a_marked_step_cannot_complete()
    {
        var s = await CreateStoresAsync();
        var turn = await s.Turns.StartAsync(Start(await s.NewAgentAsync(Ct)), Ct);
        var abandoned = await s.Steps.BeginAsync(turn, TurnStepKind.Model, _model, ct: Ct);
        var unknown = await s.Steps.BeginAsync(turn, TurnStepKind.Post, "post-hash", ct: Ct);
        var done = await s.Steps.BeginAsync(turn, TurnStepKind.Tool, "tool-hash", ct: Ct);
        Assert.True(await s.Steps.CompleteAsync(turn, done, "{}", Ct));

        Assert.True(await s.Steps.MarkUnfinishedAsync(turn, abandoned, TurnStepStatus.Abandoned, Ct));
        Assert.True(await s.Steps.MarkUnfinishedAsync(turn, unknown, TurnStepStatus.Unknown, Ct));
        Assert.False(await s.Steps.MarkUnfinishedAsync(turn, done, TurnStepStatus.Abandoned, Ct));
        Assert.False(await s.Steps.MarkUnfinishedAsync(turn, abandoned, TurnStepStatus.Unknown, Ct));
        Assert.False(await s.Steps.CompleteAsync(turn, abandoned, "{}", Ct));

        Assert.Equal(
            [TurnStepStatus.Abandoned, TurnStepStatus.Unknown, TurnStepStatus.Completed],
            (await s.Steps.ListAsync(turn, Ct)).Select(x => x.Status));
    }

    [Fact]
    public async Task Marking_a_step_with_a_final_status_other_than_abandoned_or_unknown_is_refused()
    {
        var s = await CreateStoresAsync();
        var turn = await s.Turns.StartAsync(Start(await s.NewAgentAsync(Ct)), Ct);
        var n = await s.Steps.BeginAsync(turn, TurnStepKind.Model, _model, ct: Ct);

        await Assert.ThrowsAsync<ArgumentException>(() => s.Steps.MarkUnfinishedAsync(turn, n, TurnStepStatus.Completed, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => s.Steps.MarkUnfinishedAsync(turn, n, TurnStepStatus.Pending, Ct));
    }

    [Fact]
    public async Task A_subagent_turn_keeps_its_own_steps_under_its_own_key()
    {
        var s = await CreateStoresAsync();
        var agent = await s.NewAgentAsync(Ct);
        var parent = await s.Turns.StartAsync(Start(agent), Ct);
        var child = await s.Turns.StartAsync(Start(agent, parent, depth: 1), Ct);

        var parentStep = await s.Steps.BeginAsync(parent, TurnStepKind.Model, "parent-hash", ct: Ct);
        var childFirst = await s.Steps.BeginAsync(child, TurnStepKind.Model, "child-hash", ct: Ct);
        var childSecond = await s.Steps.BeginAsync(child, TurnStepKind.Tool, "child-tool", ct: Ct);

        // Numbering restarts under each turn, and a listing never mixes the two.
        Assert.Equal([1, 1, 2], [parentStep, childFirst, childSecond]);
        Assert.Equal(["parent-hash"], (await s.Steps.ListAsync(parent, Ct)).Select(x => x.RequestHash));
        Assert.Equal(["child-hash", "child-tool"], (await s.Steps.ListAsync(child, Ct)).Select(x => x.RequestHash));
        Assert.Equal(parent, (await s.Turns.GetAsync(child, Ct))!.ParentTurnId);
        // Completing a step in one turn does not touch the same number in the other.
        Assert.True(await s.Steps.CompleteAsync(child, 1, "{}", Ct));
        Assert.Equal(TurnStepStatus.Pending, (await s.Steps.ListAsync(parent, Ct)).Single().Status);
    }

    [Fact]
    public async Task A_turn_with_no_steps_lists_none()
    {
        var s = await CreateStoresAsync();
        var turn = await s.Turns.StartAsync(Start(await s.NewAgentAsync(Ct)), Ct);

        Assert.Empty(await s.Steps.ListAsync(turn, Ct));
        Assert.Empty(await s.Steps.ListAsync(Guid.CreateVersion7(), Ct));
    }

    [Fact]
    public async Task A_completed_model_response_is_found_only_in_an_abandoned_turn_of_the_same_agent()
    {
        var s = await CreateStoresAsync();
        var agent = await s.NewAgentAsync(Ct);
        var other = await s.NewAgentAsync(Ct);
        var running = await s.Turns.StartAsync(Start(agent), Ct);
        var abandoned = await s.Turns.StartAsync(Start(agent), Ct);
        var foreign = await s.Turns.StartAsync(Start(other), Ct);
        foreach (var (turn, json) in new[] { (running, "running"), (abandoned, "abandoned"), (foreign, "foreign") })
        {
            var n = await s.Steps.BeginAsync(turn, TurnStepKind.Model, _model, ct: Ct);
            Assert.True(await s.Steps.CompleteAsync(turn, n, $$"""{"from":"{{json}}"}""", Ct));
        }

        // A turn that is still running is not a source, and neither is another agent's turn.
        Assert.Null(await s.Steps.FindAbandonedModelResponseAsync(agent, _model, Ct));
        Assert.True(await s.Turns.EndAsync(abandoned, TurnStatus.Abandoned, Ct));

        var found = await s.Steps.FindAbandonedModelResponseAsync(agent, _model, Ct);
        Assert.Contains("abandoned", found, StringComparison.Ordinal);
        Assert.Null(await s.Steps.FindAbandonedModelResponseAsync(agent, "other-hash", Ct));
    }

    [Fact]
    public async Task An_unfinished_model_step_is_not_reused()
    {
        var s = await CreateStoresAsync();
        var agent = await s.NewAgentAsync(Ct);
        var turn = await s.Turns.StartAsync(Start(agent), Ct);
        var n = await s.Steps.BeginAsync(turn, TurnStepKind.Model, _model, ct: Ct);
        Assert.True(await s.Steps.MarkUnfinishedAsync(turn, n, TurnStepStatus.Abandoned, Ct));
        Assert.True(await s.Turns.EndAsync(turn, TurnStatus.Abandoned, Ct));

        Assert.Null(await s.Steps.FindAbandonedModelResponseAsync(agent, _model, Ct));
    }

    [Fact]
    public async Task The_newest_tool_step_of_an_abandoned_turn_is_found_with_its_status()
    {
        var s = await CreateStoresAsync();
        var agent = await s.NewAgentAsync(Ct);
        var older = await s.Turns.StartAsync(Start(agent), Ct);
        var newer = await s.Turns.StartAsync(Start(agent), Ct);
        var first = await s.Steps.BeginAsync(older, TurnStepKind.Tool, "tool-hash", idempotent: true, Ct);
        Assert.True(await s.Steps.CompleteAsync(older, first, """{"ok":1}""", Ct));
        await Task.Delay(5, Ct);
        var second = await s.Steps.BeginAsync(newer, TurnStepKind.Tool, "tool-hash", idempotent: true, Ct);
        Assert.True(await s.Steps.MarkUnfinishedAsync(newer, second, TurnStepStatus.Abandoned, Ct));
        Assert.Null(await s.Steps.FindAbandonedToolStepAsync(agent, "tool-hash", Ct));
        Assert.True(await s.Turns.EndAsync(older, TurnStatus.Abandoned, Ct));
        Assert.True(await s.Turns.EndAsync(newer, TurnStatus.Abandoned, Ct));

        var found = await s.Steps.FindAbandonedToolStepAsync(agent, "tool-hash", Ct);

        Assert.NotNull(found);
        Assert.Equal(newer, found.TurnId);
        Assert.Equal(TurnStepStatus.Abandoned, found.Status);
        Assert.True(found.Idempotent);
    }
}
