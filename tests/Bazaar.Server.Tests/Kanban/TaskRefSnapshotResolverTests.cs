using System.Reflection;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Gc.Refs;

namespace Bazaar.Server.Tests.Kanban;

/// <summary>The board's snapshot of a <c>task</c> attachment on gc.send (doc 01, snapshot resolvers).</summary>
public sealed class TaskRefSnapshotResolverTests
{
    private static readonly Guid _card = Guid.Parse("00000000-0000-0000-0000-0000000000c1");

#pragma warning disable CA1852 // DispatchProxy needs an unsealed base type.
    private class StoreProxy : DispatchProxy
    {
        public TaskRecord? Card { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IKanbanTaskStore.GetTaskAsync) && args is [Guid id, _] && Card is { } c && c.Id == id
                ? Task.FromResult<TaskRecord?>(c)
                : targetMethod?.Name == nameof(IKanbanTaskStore.GetTaskAsync) ? Task.FromResult<TaskRecord?>(null) : throw new NotSupportedException(targetMethod?.Name);
    }
#pragma warning restore CA1852

    private static TaskRefSnapshotResolver Resolver(TaskRecord? card)
    {
        var store = DispatchProxy.Create<IKanbanTaskStore, StoreProxy>();
        ((StoreProxy)(object)store).Card = card;
        return new TaskRefSnapshotResolver(store);
    }

    [Fact]
    public async Task A_card_that_exists_gives_its_title_and_lower_case_state()
    {
        var now = DateTimeOffset.UnixEpoch;
        var record = new TaskRecord(_card, Guid.NewGuid(), "Ship it", TaskState.Review, null, Bazaar.RyuseiFuda.Kanban.TaskGate.None, Guid.NewGuid(), null, null, null, null, 1, now, now);
        var resolver = Resolver(record);

        Assert.Equal("task", resolver.Kind);
        Assert.Equal("""{"title":"Ship it","state":"review"}""", await resolver.ResolveAsync(_card.ToString("D"), Guid.NewGuid(), null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_missing_card_or_a_non_guid_id_gives_null()
    {
        var resolver = Resolver(null);

        Assert.Null(await resolver.ResolveAsync(_card.ToString("D"), Guid.NewGuid(), null, TestContext.Current.CancellationToken));
        Assert.Null(await resolver.ResolveAsync("not-a-guid", Guid.NewGuid(), null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_kanban_component_registers_the_resolver_for_the_task_kind()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new KanbanComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

        Assert.Contains(services, d => d.ServiceType == typeof(IEntryRefSnapshotResolver) && d.ImplementationType == typeof(TaskRefSnapshotResolver));
    }
}
