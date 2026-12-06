using Bazaar.RyuseiFuda.Kanban;
using Cdax.Core;

namespace Bazaar.Server.Reimport.KanbanTarget.RyuseiFuda.Tests;

/// <summary>
/// The principal and state mapping of the adapter (doc 76 section 6.4). The mapping must not give a principal rights it does not have:
/// a human who is not the owner acts as the system actor. The task-service calls themselves are covered by the RyuseiFuda tests.
/// </summary>
public sealed class TaskServiceReimportBoardTests
{
    private sealed class Owners(params string[] ids) : IReimportOwnerCheck
    {
        public bool IsOwner(Principal user) => ids.Contains(user.Id);
    }

    private static readonly Guid _id = Guid.Parse("44444444-4444-4444-4444-444444444444");

    // The task service is never reached by the mapping methods under test.
    private static TaskServiceReimportBoard Board(IReimportOwnerCheck owners) => new(null!, owners);

    [Fact]
    public void An_agent_with_a_guid_id_acts_as_that_agent()
    {
        var actor = Board(new FailClosedOwnerCheck()).ActorOf(Principal.Agent(_id.ToString("D")));

        Assert.Equal(new TaskActor(TaskActorKind.Agent, _id), actor);
    }

    [Fact]
    public void An_agent_without_a_guid_id_acts_with_the_narrow_system_rights()
    {
        Assert.Equal(TaskActor.SystemActor, Board(new FailClosedOwnerCheck()).ActorOf(Principal.Agent("charles")));
    }

    [Fact]
    public void A_human_is_the_owner_only_when_the_owner_check_says_so()
    {
        var user = Principal.User(_id.ToString("D"));

        Assert.Equal(TaskActor.SystemActor, Board(new FailClosedOwnerCheck()).ActorOf(user));
        Assert.Equal(new TaskActor(TaskActorKind.Owner, _id), Board(new Owners(_id.ToString("D"))).ActorOf(user));
        Assert.Equal(TaskActor.SystemActor, Board(new Owners("someone-else")).ActorOf(user));
    }

    [Fact]
    public void Services_and_the_system_act_as_the_system_actor()
    {
        var board = Board(new FailClosedOwnerCheck());

        Assert.Equal(TaskActor.SystemActor, board.ActorOf(Principal.Service("scheduler")));
        Assert.Equal(TaskActor.SystemActor, board.ActorOf(Principal.System("reimport")));
    }

    [Theory]
    [InlineData("backlog", TaskState.Backlog)]
    [InlineData("ready", TaskState.Ready)]
    [InlineData("in_progress", TaskState.InProgress)]
    [InlineData("review", TaskState.Review)]
    [InlineData("done", TaskState.Done)]
    public void The_five_columns_map_both_ways(string text, TaskState state)
    {
        Assert.True(TaskServiceReimportBoard.TryState(text, out var parsed));
        Assert.Equal(state, parsed);
        Assert.Equal(text, TaskServiceReimportBoard.StateText(state));
    }

    [Theory]
    [InlineData("withdrawn")]
    [InlineData("blocked")]
    [InlineData("Ready")]
    public void Withdrawn_blocked_and_uncanonical_text_is_not_a_target_state(string text)
    {
        Assert.False(TaskServiceReimportBoard.TryState(text, out _));
    }

    [Fact]
    public void A_withdrawn_task_reads_as_withdrawn()
    {
        Assert.Equal("withdrawn", TaskServiceReimportBoard.StateText(TaskState.Withdrawn));
    }

    [Fact]
    public void The_module_manifest_is_a_provider_on_the_kanban_target_and_is_off_by_default()
    {
        var manifest = ReimportKanbanTargetRyuseiFudaComponent.ManifestDefinition;

        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["kanban", "reimport-kanban-target"], manifest.DependsOn);
    }
}
