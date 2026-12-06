using System.Reflection;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Settings;
using Bazaar.Server.Tests.Settings;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Kanban;

/// <summary>
/// The per-project <c>kanban.*</c> settings the task service applies (doc 12, Settings): project keys are read with the
/// project id as scope, the install key with the empty scope, and a pin by a non-owner is refused when the pin permission is owner.
/// </summary>
public sealed class TaskPolicySourceTests
{
    private static readonly SettingActor _owner = new(Principal.User("owner-dom"), SettingRole.Owner);
    private static readonly Guid _projectA = Guid.Parse("11111111-1111-7111-8111-111111111111");
    private static readonly Guid _projectB = Guid.Parse("22222222-2222-7222-8222-222222222222");
    private static readonly Guid _agent = Guid.Parse("aaaaaaaa-aaaa-7aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid _gc = Guid.Parse("33333333-3333-7333-8333-333333333333");
    private static readonly Guid _message = Guid.Parse("44444444-4444-7444-8444-444444444444");

    private static InMemorySettingStore Open() =>
        new(new SettingRegistry(KanbanSettings.All, BazaarSettingScopes.Catalogue), new InMemorySettingAuditSink());

    [Fact]
    public async Task Project_keys_are_read_per_project()
    {
        var store = Open();
        await store.SetAsync(KanbanSettings.ReviewMinLinks, 3, _owner, _projectA.ToString(), TestContext.Current.CancellationToken);
        await store.SetAsync(KanbanSettings.ReviewerUngatedDone, false, _owner, _projectA.ToString(), TestContext.Current.CancellationToken);
        var policy = new SettingStoreTaskPolicySource(store);

        var a = await policy.GetAsync(_projectA, TestContext.Current.CancellationToken);
        var b = await policy.GetAsync(_projectB, TestContext.Current.CancellationToken);

        Assert.Equal(3, a.ReviewMinLinks);
        Assert.False(a.ReviewerUngatedDone);
        Assert.Equal(KanbanSettings.ReviewMinLinks.Default, b.ReviewMinLinks);
        Assert.True(b.ReviewerUngatedDone);
    }

    [Fact]
    public async Task Auto_ready_and_pin_permission_follow_the_project_setting()
    {
        var store = Open();
        await store.SetAsync(KanbanSettings.AutoReady, false, _owner, _projectA.ToString(), TestContext.Current.CancellationToken);
        await store.SetAsync(KanbanSettings.PinPermission, KanbanPinAccess.Owner, _owner, _projectA.ToString(), TestContext.Current.CancellationToken);
        var policy = new SettingStoreTaskPolicySource(store);

        var a = await policy.GetAsync(_projectA, TestContext.Current.CancellationToken);
        var b = await policy.GetAsync(_projectB, TestContext.Current.CancellationToken);

        Assert.False(a.AutoReady);
        Assert.Equal(KanbanPinAccess.Owner, a.PinPermission);
        Assert.True(b.AutoReady);
        Assert.Equal(KanbanPinAccess.AnyMember, b.PinPermission);
    }

    [Fact]
    public async Task Max_blockers_is_an_install_key_read_with_the_empty_scope()
    {
        var store = Open();
        await store.SetAsync(KanbanSettings.MaxBlockersPerTask, 7, _owner, string.Empty, TestContext.Current.CancellationToken);
        var policy = new SettingStoreTaskPolicySource(store);

        var options = await policy.GetAsync(_projectA, TestContext.Current.CancellationToken);

        Assert.Equal(7, options.MaxBlockersPerTask);
    }

    [Fact]
    public async Task Max_tasks_per_project_is_an_install_key_read_with_the_empty_scope()
    {
        var store = Open();
        await store.SetAsync(KanbanSettings.MaxTasksPerProject, 250, _owner, string.Empty, TestContext.Current.CancellationToken);
        var policy = new SettingStoreTaskPolicySource(store);

        var options = await policy.GetAsync(_projectA, TestContext.Current.CancellationToken);

        Assert.Equal(250, options.MaxTasksPerProject);
    }

    [Fact]
    public async Task Fixed_source_returns_its_options_for_every_project()
    {
        var fixedOptions = new TaskServiceOptions { ReviewMinLinks = 4 };
        var policy = new FixedTaskPolicySource(fixedOptions);

        Assert.Same(fixedOptions, await policy.GetAsync(_projectA, TestContext.Current.CancellationToken));
        Assert.Same(fixedOptions, await policy.GetAsync(_projectB, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_non_owner_pin_is_refused_when_pin_permission_is_owner_and_nothing_is_written()
    {
        var store = Open();
        await store.SetAsync(KanbanSettings.PinPermission, KanbanPinAccess.Owner, _owner, _projectA.ToString(), TestContext.Current.CancellationToken);
        var proxy = DispatchProxy.Create<IKanbanTaskStore, RecordingStore>();
        var recording = (RecordingStore)(object)proxy;
        var service = new TaskService(proxy, policy: new SettingStoreTaskPolicySource(store));

        var result = await service.CreateFromMessageAsync(
            _projectA, _gc, _message, "a card", new TaskActor(TaskActorKind.Agent, _agent), TestContext.Current.CancellationToken);

        Assert.Equal(CreateFromMessageStatus.NotAuthorised, result.Status);
        Assert.Null(result.TaskId);
        Assert.Equal(0, recording.Calls);
    }

    /// <summary>Counts store calls. A pin refused before the store is reached never calls it.</summary>
    public class RecordingStore : DispatchProxy
    {
        public int Calls { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Calls++;
            return null;
        }
    }
}
