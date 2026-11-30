using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Reimport.KanbanTarget.Tests;

/// <summary>The Kanban re-import target (doc 76 sections 6.2, 6.4): writes only through the board, gate refusals are data.</summary>
public sealed class KanbanTaskTargetTests
{
    private static readonly Principal _owner = Principal.User("owner");
    private static readonly ReimportAttribution _via = new(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Guid _task = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid _agent = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private sealed class FakeBoard : IKanbanReimportBoard
    {
        public Dictionary<Guid, KanbanTaskView> Tasks { get; } = [];

        public List<string> Calls { get; } = [];

        public KanbanBoardResult? TransitionResult { get; set; }

        public KanbanBoardResult? AssignResult { get; set; }

        public Principal? LastActor { get; private set; }

        public string? LastVia { get; private set; }

        public ValueTask<KanbanTaskView?> GetAsync(Guid taskId, CancellationToken ct) =>
            ValueTask.FromResult(Tasks.TryGetValue(taskId, out var t) ? t : null);

        public ValueTask<KanbanBoardResult> TransitionAsync(Guid taskId, string state, Principal actor, string via, long expectedVersion, CancellationToken ct)
        {
            Calls.Add($"transition:{state}@{expectedVersion}");
            LastActor = actor;
            LastVia = via;
            if (TransitionResult is { } result)
            {
                return ValueTask.FromResult(result);
            }

            Tasks[taskId] = Tasks[taskId] with { State = state, Version = expectedVersion + 1 };
            return ValueTask.FromResult(KanbanBoardResult.Applied(expectedVersion + 1));
        }

        public ValueTask<KanbanBoardResult> AssignAsync(Guid taskId, Guid? ownerAgentId, Principal actor, long expectedVersion, CancellationToken ct)
        {
            Calls.Add($"assign:{ownerAgentId?.ToString("D") ?? "none"}@{expectedVersion}");
            if (AssignResult is { } result)
            {
                return ValueTask.FromResult(result);
            }

            Tasks[taskId] = Tasks[taskId] with { OwnerAgentId = ownerAgentId, Version = expectedVersion + 1 };
            return ValueTask.FromResult(KanbanBoardResult.Applied(expectedVersion + 1));
        }
    }

    private static (KanbanTaskTarget Target, FakeBoard Board) Rig(string state = "backlog", Guid? owner = null)
    {
        var board = new FakeBoard();
        board.Tasks[_task] = new KanbanTaskView(state, owner, 7);
        return (new KanbanTaskTarget(board), board);
    }

    private static Dictionary<string, string?> Fields(params (string Key, string? Value)[] fields) =>
        fields.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);

    [Fact]
    public void The_target_declares_its_kind_mode_and_choices()
    {
        var (target, _) = Rig();

        Assert.Equal("kanban_task", target.Kind);
        Assert.Equal(TargetWriteMode.InPlaceVersioned, target.Mode);
        Assert.Contains(ConflictChoice.KeepOurs, target.ConflictChoices);
        Assert.Contains(ConflictChoice.TakeTheirs, target.ConflictChoices);
    }

    [Theory]
    [InlineData("Backlog", "backlog")]
    [InlineData("In progress", "in_progress")]
    [InlineData("IN-PROGRESS", "in_progress")]
    [InlineData(" review ", "review")]
    [InlineData("Done", "done")]
    public void Column_names_in_common_spellings_project_to_one_canonical_text(string value, string expected)
    {
        Assert.True(KanbanFieldProjection.Instance.TryProject("state", value, out var projected, out _));
        Assert.Equal(expected, projected);
    }

    [Theory]
    [InlineData("Blocked")]
    [InlineData("Withdrawn")]
    [InlineData("Archived")]
    public void Blocked_withdrawn_and_unknown_columns_are_rejected_as_data(string value)
    {
        Assert.False(KanbanFieldProjection.Instance.TryProject("state", value, out var projected, out var reason));
        Assert.Null(projected);
        Assert.False(string.IsNullOrEmpty(reason));
    }

    [Fact]
    public void The_owner_projects_to_a_dashed_guid_or_empty_and_anything_else_is_rejected()
    {
        Assert.True(KanbanFieldProjection.Instance.TryProject("owner", _agent.ToString("N").ToUpperInvariant(), out var guid, out _));
        Assert.Equal(_agent.ToString("D"), guid);
        Assert.True(KanbanFieldProjection.Instance.TryProject("owner", "  ", out var none, out _));
        Assert.Equal(string.Empty, none);
        Assert.False(KanbanFieldProjection.Instance.TryProject("owner", "charles", out _, out _));
        Assert.False(KanbanFieldProjection.Instance.TryProject("title", "x", out _, out _));
    }

    [Fact]
    public async Task Ours_is_the_board_state_and_a_missing_task_is_empty_and_not_writable()
    {
        var (target, _) = Rig("in_progress", _agent);

        var ours = await target.ReadOursAsync(_task.ToString("D"), CancellationToken.None);

        Assert.Equal("in_progress", ours["state"]);
        Assert.Equal(_agent.ToString("D"), ours["owner"]);
        Assert.Empty(await target.ReadOursAsync(Guid.NewGuid().ToString("D"), CancellationToken.None));
        Assert.False(await target.IsWritableAsync("not-a-guid", CancellationToken.None));
        Assert.False(await target.IsWritableAsync(Guid.NewGuid().ToString("D"), CancellationToken.None));
        Assert.True(await target.IsWritableAsync(_task.ToString("D"), CancellationToken.None));
    }

    [Fact]
    public async Task A_withdrawn_task_is_read_only_and_never_written()
    {
        var (target, board) = Rig("withdrawn");

        Assert.False(await target.IsWritableAsync(_task.ToString("D"), CancellationToken.None));
        var result = await target.ApplyAsync(_task.ToString("D"), Fields(("state", "ready")), _owner, _via, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(KanbanTaskTarget.NotWritable, result.ErrorCode);
        Assert.Empty(board.Calls);
    }

    [Fact]
    public async Task A_state_change_goes_through_the_board_transition_with_the_actor_and_the_reimport_attribution()
    {
        var (target, board) = Rig();

        var result = await target.ApplyAsync(_task.ToString("D"), Fields(("state", "ready")), _owner, _via, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal("8", result.NewVersion);
        Assert.Equal(["transition:ready@7"], board.Calls);
        Assert.Equal(_owner, board.LastActor);
        Assert.Equal("reimport:" + _via.SessionId.ToString("D"), board.LastVia);
    }

    [Fact]
    public async Task State_and_owner_chain_the_version_and_the_state_is_written_first()
    {
        var (target, board) = Rig();

        var result = await target.ApplyAsync(
            _task.ToString("D"), Fields(("owner", _agent.ToString("D")), ("state", "ready")), _owner, _via, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(["transition:ready@7", $"assign:{_agent:D}@8"], board.Calls);
        Assert.Equal(_agent, board.Tasks[_task].OwnerAgentId);
    }

    [Fact]
    public async Task An_empty_owner_unassigns()
    {
        var (target, board) = Rig("ready", _agent);

        var result = await target.ApplyAsync(_task.ToString("D"), Fields(("owner", string.Empty)), _owner, _via, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(["assign:none@7"], board.Calls);
        Assert.Null(board.Tasks[_task].OwnerAgentId);
    }

    [Fact]
    public async Task A_gate_refusal_is_returned_as_data_and_nothing_else_is_written()
    {
        var (target, board) = Rig();
        board.TransitionResult = KanbanBoardResult.Refused("blocked_by_unfinished", "two blockers are not done");

        var result = await target.ApplyAsync(
            _task.ToString("D"), Fields(("state", "in_progress"), ("owner", _agent.ToString("D"))), _owner, _via, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal("blocked_by_unfinished", result.ErrorCode);
        Assert.Equal(["transition:in_progress@7"], board.Calls);
        Assert.Null(board.Tasks[_task].OwnerAgentId);
    }

    [Fact]
    public async Task An_owner_refusal_after_the_state_applied_is_reported_as_a_partial_write()
    {
        var (target, board) = Rig();
        board.AssignResult = KanbanBoardResult.Refused("not_authorised");

        var result = await target.ApplyAsync(
            _task.ToString("D"), Fields(("state", "ready"), ("owner", _agent.ToString("D"))), _owner, _via, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(KanbanTaskTarget.PartialWrite, result.ErrorCode);
        Assert.Contains("state", result.ErrorDetail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("due")]
    public async Task A_field_with_no_board_writer_is_refused_before_any_write(string field)
    {
        var (target, board) = Rig();

        var result = await target.ApplyAsync(_task.ToString("D"), Fields((field, "x")), _owner, _via, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(KanbanTaskTarget.UnsupportedField, result.ErrorCode);
        Assert.Empty(board.Calls);
    }

    [Fact]
    public async Task A_null_value_never_clears_a_field()
    {
        var (target, board) = Rig("ready", _agent);

        var result = await target.ApplyAsync(_task.ToString("D"), Fields(("owner", null)), _owner, _via, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Empty(board.Calls);
    }

    [Fact]
    public async Task The_module_registers_a_target_that_writes_nothing_until_a_board_is_bound()
    {
        var services = new ServiceCollection();
        new ReimportKanbanTargetComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var target = Assert.Single(provider.GetServices<IReimportTarget>());

        Assert.Equal("kanban_task", target.Kind);
        Assert.False(await target.IsWritableAsync(_task.ToString("D"), CancellationToken.None));
        var write = await target.ApplyAsync(_task.ToString("D"), Fields(("state", "ready")), _owner, _via, CancellationToken.None);
        Assert.False(write.Ok);
    }

    [Fact]
    public void The_module_manifest_is_a_provider_that_depends_on_reimport_and_is_off_by_default()
    {
        var manifest = ReimportKanbanTargetComponent.ManifestDefinition;

        Assert.Equal("reimport-kanban-target", manifest.Id);
        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["reimport"], manifest.DependsOn);
        Assert.Equal(["reimport-target:kanban_task"], manifest.Provides);
    }
}
