using System.Reflection;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OfflineSync.Kanban.Tests;

public sealed class KanbanTransitionCheckerTests
{
    private static readonly Guid _task = Guid.NewGuid();
    private static readonly Guid _blocker = Guid.NewGuid();

    // Only GetTaskAsync and ListBlockersAsync are implemented; any other call fails the test.
#pragma warning disable CA1852 // DispatchProxy needs an unsealed base type.
    private class StoreProxy : DispatchProxy
    {
        public Dictionary<Guid, TaskState> States { get; } = [];

        public List<TaskEdge> Edges { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(IKanbanTaskStore.GetTaskAsync):
                    var id = (Guid)args![0]!;
                    return Task.FromResult(States.TryGetValue(id, out var state) ? Record(id, state) : null);
                case nameof(IKanbanTaskStore.ListBlockersAsync):
                    return Task.FromResult<IReadOnlyList<TaskEdge>>([.. Edges.Where(e => e.BlockedId == (Guid)args![0]!)]);
                default:
                    throw new NotSupportedException(targetMethod.Name);
            }
        }

        private static TaskRecord Record(Guid id, TaskState state) =>
            new(id, Guid.Empty, "t", state, null, default, Guid.Empty, null, null, null, null, 1, default, default);
    }

#pragma warning restore CA1852

    private static (KanbanTransitionChecker Checker, StoreProxy Store) Make()
    {
        var store = DispatchProxy.Create<IKanbanTaskStore, StoreProxy>();
        var proxy = (StoreProxy)(object)store;
        proxy.States[_task] = TaskState.Backlog;
        return (new KanbanTransitionChecker(store), proxy);
    }

    [Theory]
    [InlineData("Backlog", "Ready", true)]
    [InlineData("Ready", "In progress", true)]
    [InlineData("Ready", "InProgress", true)]
    [InlineData("In progress", "Review", false)]
    [InlineData("Review", "Done", false)]
    [InlineData("Backlog", "Done", false)]
    [InlineData("Backlog", "Blocked", false)]
    [InlineData("Ready", "Withdrawn", false)]
    [InlineData("Ready", "Nonsense", false)]
    [InlineData("Ready", "Ready", true)]
    public async Task Moves_follow_the_table_and_need_no_evidence_the_offline_write_lacks(string from, string to, bool allowed)
    {
        var (checker, _) = Make();

        var decision = await checker.CheckAsync(_task.ToString("D"), from, to, TestContext.Current.CancellationToken);

        Assert.Equal(allowed, decision.Allowed);
        Assert.Equal(allowed, decision.Reason is null);
    }

    [Fact]
    public async Task An_unfinished_blocker_refuses_the_move()
    {
        var (checker, store) = Make();
        store.States[_blocker] = TaskState.InProgress;
        store.Edges.Add(new TaskEdge(_blocker, _task));

        var refused = await checker.CheckAsync(_task.ToString("D"), "Backlog", "Ready", TestContext.Current.CancellationToken);
        store.States[_blocker] = TaskState.Done;
        var allowed = await checker.CheckAsync(_task.ToString("D"), "Backlog", "Ready", TestContext.Current.CancellationToken);

        Assert.False(refused.Allowed);
        Assert.True(allowed.Allowed);
    }

    [Fact]
    public async Task An_unknown_task_is_refused()
    {
        var (checker, _) = Make();

        Assert.False((await checker.CheckAsync(Guid.NewGuid().ToString("D"), "Backlog", "Ready", TestContext.Current.CancellationToken)).Allowed);
        Assert.False((await checker.CheckAsync("not-a-guid", "Backlog", "Ready", TestContext.Current.CancellationToken)).Allowed);
    }

    [Fact]
    public async Task A_first_status_must_be_backlog()
    {
        var (checker, _) = Make();

        Assert.True((await checker.CheckAsync(_task.ToString("D"), null, "Backlog", TestContext.Current.CancellationToken)).Allowed);
        Assert.False((await checker.CheckAsync(_task.ToString("D"), null, "Done", TestContext.Current.CancellationToken)).Allowed);
    }

    [Fact]
    public void Component_provides_the_checker_and_manifest_is_complete()
    {
        var manifest = OfflineSyncKanbanComponent.ManifestDefinition;
        Assert.False(string.IsNullOrWhiteSpace(manifest.Description));
        Assert.NotEmpty(manifest.Tags!);

        var services = new ServiceCollection();
        new OfflineSyncKanbanComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton(DispatchProxy.Create<IKanbanTaskStore, StoreProxy>());
        using var sp = services.BuildServiceProvider();

        Assert.IsType<KanbanTransitionChecker>(sp.GetRequiredService<Bazaar.Server.OfflineSync.Rules.ITransitionChecker>());
    }
}
