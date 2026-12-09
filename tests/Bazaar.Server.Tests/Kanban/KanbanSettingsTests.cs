using System.Text.Json;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Settings;
using Bazaar.Server.Tests.Settings;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Kanban;

/// <summary>
/// The <c>kanban.*</c> settings from doc 12 (Settings table): all twelve are registered with their documented defaults, the
/// shipped defaults the task service uses agree with them, and each documented floor refuses a looser value on write.
/// </summary>
public sealed class KanbanSettingsTests
{
    private static readonly SettingActor _owner = new(Principal.User("owner-dom"), SettingRole.Owner);
    private static readonly Guid _project = Guid.Parse("11111111-1111-7111-8111-111111111111");

    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);

    private static (InMemorySettingStore Store, InMemorySettingAuditSink Sink) Open()
    {
        var sink = new InMemorySettingAuditSink();
        return (new InMemorySettingStore(new SettingRegistry(KanbanSettings.All, BazaarSettingScopes.Catalogue), sink), sink);
    }

    [Theory]
    [InlineData("kanban.auto_ready", "true")]
    [InlineData("kanban.reopen_downstream", "\"hold\"")]
    [InlineData("kanban.blocked_start_roles", "\"owner\"")]
    [InlineData("kanban.review_min_links", "1")]
    [InlineData("kanban.reviewer_ungated_done", "true")]
    [InlineData("kanban.abandoned_satisfies_blockers", "false")]
    [InlineData("kanban.due_mode", "\"soft\"")]
    [InlineData("kanban.acceptance_required", "false")]
    [InlineData("kanban.pin_permission", "\"any_member\"")]
    [InlineData("kanban.pr_closed_unmerged", "\"hold_flagged\"")]
    [InlineData("kanban.board_scope", "\"project\"")]
    [InlineData("kanban.max_blockers_per_task", "50")]
    [InlineData("kanban.max_tasks_per_project", "10000")]
    public void Each_registered_key_has_its_documented_default(string name, string defaultJson)
    {
        var definition = KanbanSettings.All.Single(d => d.Name == name);

        Assert.Equal(defaultJson, definition.DefaultValueJson);
    }

    [Fact]
    public void All_thirteen_documented_keys_are_registered_once()
    {
        var names = new KanbanSettingContribution().Settings.Select(d => d.Name).ToArray();

        Assert.Equal(13, names.Length);
        Assert.Equal(names.Length, names.Distinct().Count());
        Assert.All(names, name => Assert.StartsWith("kanban.", name));
        // The composed registry would reject a duplicate, so building it proves the set composes.
        Assert.True(new SettingRegistry(KanbanSettings.All, BazaarSettingScopes.Catalogue).TryGet("kanban.max_tasks_per_project", out _));
    }

    [Fact]
    public void The_shipped_task_service_defaults_match_the_registered_defaults()
    {
        var options = new TaskServiceOptions();

        Assert.Equal(KanbanSettings.MaxBlockersPerTask.Default, options.MaxBlockersPerTask);
        Assert.Equal(KanbanSettings.ReviewMinLinks.Default, options.ReviewMinLinks);
        Assert.Equal(KanbanSettings.AutoReady.Default, options.AutoReady);
        Assert.Equal(KanbanSettings.ReviewerUngatedDone.Default, options.ReviewerUngatedDone);
        Assert.Equal(KanbanSettings.AcceptanceRequired.Default, options.AcceptanceRequired);
    }

    [Theory]
    [InlineData("kanban.review_min_links", "6")]
    [InlineData("kanban.review_min_links", "-1")]
    [InlineData("kanban.max_blockers_per_task", "0")]
    [InlineData("kanban.max_tasks_per_project", "0")]
    public async Task A_value_past_a_documented_floor_is_refused_and_stores_nothing(string name, string proposed)
    {
        var (store, sink) = Open();

        var result = await store.SetJsonAsync(name, Json(proposed), _owner, "", TestContext.Current.CancellationToken);

        Assert.Equal(SettingWriteOutcome.Rejected, result.Outcome);
        Assert.Null(store.StoredJson(name));
        Assert.Equal(SettingWriteOutcome.Rejected, Assert.Single(sink.Entries).Outcome);
    }

    [Fact]
    public async Task A_project_scoped_value_applies_to_its_project_only()
    {
        var (store, _) = Open();

        await store.SetAsync(KanbanSettings.AutoReady, false, _owner, _project.ToString(), TestContext.Current.CancellationToken);

        Assert.False(await store.GetAsync(KanbanSettings.AutoReady, _project.ToString(), TestContext.Current.CancellationToken));
        Assert.True(await store.GetAsync(KanbanSettings.AutoReady, "", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Allowing_an_abandoned_blocker_to_satisfy_dependents_is_held_for_owner_approval()
    {
        var (store, _) = Open();

        var result = await store.SetAsync(KanbanSettings.AbandonedSatisfiesBlockers, true, _owner, _project.ToString(), TestContext.Current.CancellationToken);

        Assert.Equal(SettingWriteOutcome.PendingApproval, result.Outcome);
        Assert.False(await store.GetAsync(KanbanSettings.AbandonedSatisfiesBlockers, _project.ToString(), TestContext.Current.CancellationToken));
    }
}
