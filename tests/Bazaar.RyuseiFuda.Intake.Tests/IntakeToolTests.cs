using System.Reflection;
using System.Text.Json;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.RyuseiFuda.Roadmap;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;

namespace Bazaar.RyuseiFuda.Intake.Tests;

/// <summary>The tool's refusals that need no storage, and the proposer (docs/design/12, "Agent task creation (intake)" [PROPOSED]).</summary>
public sealed class IntakeToolTests
{
    private static readonly Guid _project = Guid.CreateVersion7();

    public class StoreProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException("The store must not be reached: " + targetMethod?.Name);
    }

    private sealed class FakeObjectives(params IntakeObjective[] all) : IIntakeObjectives
    {
        public Task<IReadOnlyList<IntakeObjective>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<IntakeObjective>>(all);
    }

    private static KanbanCreateTaskTool NewTool(IntakeOptions options, params IntakeObjective[] objectives) =>
        new(new TaskService(DispatchProxy.Create<IKanbanTaskStore, StoreProxy>()), new FakeObjectives(objectives), options);

    /// <summary>A directory that knows only the listed agents; <c>active</c> says whether they are active.</summary>
    private sealed class FakeDirectory(bool active, params Guid[] known) : IRyuseiAgentDirectory
    {
        public Task<RyuseiAgentLookup> ResolveAsync(Guid callerAgentId, IReadOnlyCollection<Guid> targetAgentIds, CancellationToken ct) =>
            Task.FromResult(new RyuseiAgentLookup(null, [.. targetAgentIds.Where(known.Contains).Select(id => new RyuseiTargetInfo(id, _project, active))]));
    }

    private static IntakeOptions On(IntakeMode mode = IntakeMode.Objective) => new() { Mode = mode, ProjectId = _project };

    private static ToolCallContext Context(Guid? gc) => new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), 0, gc);

    private static async Task<string> StatusAsync(KanbanCreateTaskTool tool, string json, ToolCallContext context)
    {
        var reply = await tool.ExecuteAsync(JsonElement.Parse(json), context, TestContext.Current.CancellationToken);
        return JsonElement.Parse(reply).GetProperty("status").GetString()!;
    }

    private static IntakeObjective Objective(string path, RoadmapStatus status, int open = 0, bool depsDone = true) =>
        new(path, path, status, open, open, depsDone);

    [Fact]
    public async Task Mode_off_refuses()
    {
        var tool = NewTool(On(IntakeMode.Off));
        Assert.Equal("mode_off", await StatusAsync(tool, """{"title":"x"}""", Context(Guid.CreateVersion7())));
    }

    [Fact]
    public async Task A_turn_with_no_gc_is_refused()
    {
        var tool = NewTool(On(), Objective("o.md", RoadmapStatus.Active));
        Assert.Equal("no_gc", await StatusAsync(tool, """{"title":"x","objective":"o.md"}""", Context(null)));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"title":""}""")]
    [InlineData("""{"title":"x","assigneeAgentId":"nope"}""")]
    [InlineData("""{"title":"x","objective":5}""")]
    public async Task Bad_arguments_are_refused(string json)
    {
        var tool = NewTool(On(), Objective("o.md", RoadmapStatus.Active));
        Assert.Equal("invalid_arguments", await StatusAsync(tool, json, Context(Guid.CreateVersion7())));
    }

    [Fact]
    public async Task An_assignee_counts_only_when_the_directory_knows_it_as_an_active_agent()
    {
        // A real model hands a card to the one id it always sees, the owner's (loop evaluation, 2026-12-13): a person, an unknown id and a resting agent do not count.
        var ct = TestContext.Current.CancellationToken;
        var caller = Guid.CreateVersion7();
        var person = Guid.CreateVersion7();
        var resting = Guid.CreateVersion7();
        var active = Guid.CreateVersion7();
        Assert.False(await KanbanCreateTaskTool.IsActiveAgentAsync(new FakeDirectory(active: false, resting), caller, person, ct));
        Assert.False(await KanbanCreateTaskTool.IsActiveAgentAsync(new FakeDirectory(active: false, resting), caller, resting, ct));
        Assert.True(await KanbanCreateTaskTool.IsActiveAgentAsync(new FakeDirectory(active: true, active), caller, active, ct));
        Assert.True(await KanbanCreateTaskTool.IsActiveAgentAsync(null, caller, person, ct));
    }

    [Fact]
    public async Task Objective_mode_needs_an_objective_that_exists_and_is_open()
    {
        var tool = NewTool(On(), Objective("o.md", RoadmapStatus.Active), Objective("done.md", RoadmapStatus.Done));
        var gc = Context(Guid.CreateVersion7());

        Assert.Equal("no_objective", await StatusAsync(tool, """{"title":"x"}""", gc));
        Assert.Equal("unknown_objective", await StatusAsync(tool, """{"title":"x","objective":"missing.md"}""", gc));
        Assert.Equal("objective_closed", await StatusAsync(tool, """{"title":"x","objective":"done.md"}""", gc));
    }

    [Fact]
    public async Task A_freehand_proposer_lists_the_objectives_without_saying_what_to_do_with_them()
    {
        var source = new ObjectiveProposerContextSource(new FakeObjectives(Objective("roadmap/objectives/a.md", RoadmapStatus.Active)), On());

        var items = await source.ReadAsync(
            new TurnContextRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), default, "mention", []) { Profile = HarnessProfile.Freehand },
            TestContext.Current.CancellationToken);

        var text = Assert.Single(items).Text;
        Assert.Contains("roadmap/objectives/a.md", text, StringComparison.Ordinal);
        Assert.DoesNotContain("kanban.create_task", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_proposer_lists_only_active_unstarted_objectives_whose_dependencies_are_done()
    {
        var source = new ObjectiveProposerContextSource(new FakeObjectives(
            Objective("roadmap/objectives/a.md", RoadmapStatus.Active),
            Objective("roadmap/objectives/started.md", RoadmapStatus.Active, open: 2),
            Objective("roadmap/objectives/waiting.md", RoadmapStatus.Active, depsDone: false),
            Objective("roadmap/objectives/planned.md", RoadmapStatus.Planned)), On());

        var items = await source.ReadAsync(new TurnContextRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), default, "mention", []), TestContext.Current.CancellationToken);

        var item = Assert.Single(items);
        Assert.Contains("roadmap/objectives/a.md", item.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("started.md", item.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("waiting.md", item.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("planned.md", item.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_proposer_is_silent_when_off_or_when_nothing_needs_cards()
    {
        var request = new TurnContextRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), default, "mention", []);
        var ct = TestContext.Current.CancellationToken;
        Assert.Empty(await new ObjectiveProposerContextSource(new FakeObjectives(Objective("a.md", RoadmapStatus.Active)), On(IntakeMode.Off)).ReadAsync(request, ct));
        Assert.Empty(await new ObjectiveProposerContextSource(new FakeObjectives(Objective("a.md", RoadmapStatus.Active, open: 1)), On()).ReadAsync(request, ct));
    }
}
