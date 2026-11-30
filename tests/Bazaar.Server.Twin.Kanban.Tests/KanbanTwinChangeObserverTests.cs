using Bazaar.Server.Projects;
using Bazaar.Server.Twin;
using Bazaar.Server.Twin.Kanban;

namespace Bazaar.Server.Twin.Kanban.Tests;

public sealed class KanbanTwinChangeObserverTests
{
    private static readonly Guid _alpha = Guid.Parse("0196a7c4-0000-7000-8000-0000000000a1");

    private sealed class Signal : ITwinChangeSignal
    {
        public List<(string Project, TwinChangeKind Kind)> Calls { get; } = [];

        public Task NotifyAsync(string projectId, TwinChangeKind kind, CancellationToken ct)
        {
            Calls.Add((projectId, kind));
            return Task.CompletedTask;
        }
    }

    private sealed class Projects : IProjectStore
    {
        public Task<ProjectRecord?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<ProjectRecord?>(id == _alpha ? new ProjectRecord(_alpha, "alpha", "Alpha", default, "owner", DateTimeOffset.UnixEpoch, 1) : null);

        public Task<ProjectRecord?> GetAsync(string slug, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ProjectWriteResult> CreateAsync(ProjectActor actor, string slug, string title, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ProjectWriteResult> AddMemberAsync(ProjectActor actor, string slug, ProjectPrincipalKind kind, Guid principalId, ProjectRole role, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ProjectWriteResult> EndMembershipAsync(ProjectActor actor, string slug, ProjectPrincipalKind kind, Guid principalId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ProjectWriteResult> ArchiveAsync(ProjectActor actor, string slug, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ProjectMemberRecord>> ListMembersAsync(string slug, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_board_change_signals_the_project_slug_as_a_kanban_edit()
    {
        var signal = new Signal();
        await new KanbanTwinChangeObserver(() => new Projects(), () => signal).OnBoardChangedAsync(_alpha, CancellationToken.None);

        Assert.Equal([("alpha", TwinChangeKind.KanbanEdited)], signal.Calls);
    }

    [Fact]
    public async Task An_unknown_board_or_a_missing_module_signals_nothing()
    {
        var signal = new Signal();
        await new KanbanTwinChangeObserver(() => new Projects(), () => signal).OnBoardChangedAsync(Guid.NewGuid(), CancellationToken.None);
        await new KanbanTwinChangeObserver(() => null, () => signal).OnBoardChangedAsync(_alpha, CancellationToken.None);
        await new KanbanTwinChangeObserver(() => new Projects(), () => null).OnBoardChangedAsync(_alpha, CancellationToken.None);

        Assert.Empty(signal.Calls);
    }
}
