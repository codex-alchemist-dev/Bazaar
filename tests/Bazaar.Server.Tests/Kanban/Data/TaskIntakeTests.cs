using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Kanban.Data;

/// <summary>Agent task creation on the task service (docs/design/12, "Agent task creation (intake)" [PROPOSED]): the card, its link and event, duplicates and caps.</summary>
public sealed class TaskIntakeTests(KanbanDb db) : IClassFixture<KanbanDb>
{
    private const string _objective = "roadmap/objectives/ship-notes.md";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private TaskService NewService() => RyuseiFudaPostgresFactory.CreateTaskService(db.DataSource, Bazaar.Server.Tests.Souls.SoulDb.Shared);

    private static TaskActor NewAgent() => new(TaskActorKind.Agent, Guid.CreateVersion7());

    [Fact]
    public async Task A_new_card_is_in_backlog_with_its_objective_link_and_an_agent_created_event()
    {
        SkipWithoutDatabase();
        var (gcId, _) = await db.CreateGcWithMessageAsync();
        var project = Guid.CreateVersion7();
        var agent = NewAgent();

        var result = await NewService().CreateAsync(new IntakeCreateRequest(project, gcId, "Write the notes", _objective, 5, 5), agent, Ct);

        Assert.Equal(IntakeCreateStatus.Created, result.Status);
        var card = Assert.IsType<Guid>(result.TaskId);
        await using var cmd = db.DataSource.CreateCommand("""
            SELECT t.state, t.origin_message_id IS NULL, l.ref, e.actor
            FROM tasks t
            JOIN task_links l ON l.task_id = t.id AND l.kind = 'vault_doc'
            JOIN task_events e ON e.task_id = t.id AND e.kind = 'task.created'
            WHERE t.id = $1
            """);
        cmd.Parameters.AddWithValue(card);
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal("backlog", reader.GetString(0));
        Assert.True(reader.GetBoolean(1));
        Assert.Equal(_objective, reader.GetString(2));
        Assert.Equal(agent.ToText(), reader.GetString(3));
    }

    [Fact]
    public async Task The_same_title_for_the_same_objective_is_a_duplicate_until_the_card_is_done()
    {
        SkipWithoutDatabase();
        var (gcId, _) = await db.CreateGcWithMessageAsync();
        var project = Guid.CreateVersion7();
        var service = NewService();
        var first = await service.CreateAsync(new IntakeCreateRequest(project, gcId, "Write the notes", _objective, 5, 5), NewAgent(), Ct);

        var again = await service.CreateAsync(new IntakeCreateRequest(project, gcId, "  write   THE notes ", _objective, 5, 5), NewAgent(), Ct);
        var otherObjective = await service.CreateAsync(new IntakeCreateRequest(project, gcId, "Write the notes", "roadmap/objectives/other.md", 5, 5), NewAgent(), Ct);

        Assert.Equal(IntakeCreateStatus.Duplicate, again.Status);
        Assert.Equal(first.TaskId, again.TaskId);
        Assert.Equal(IntakeCreateStatus.Created, otherObjective.Status);
    }

    [Fact]
    public async Task An_objective_stops_at_its_cap_but_another_objective_does_not()
    {
        SkipWithoutDatabase();
        var (gcId, _) = await db.CreateGcWithMessageAsync();
        var project = Guid.CreateVersion7();
        var service = NewService();
        Assert.Equal(IntakeCreateStatus.Created, (await service.CreateAsync(new IntakeCreateRequest(project, gcId, "One", _objective, 2, 10), NewAgent(), Ct)).Status);
        Assert.Equal(IntakeCreateStatus.Created, (await service.CreateAsync(new IntakeCreateRequest(project, gcId, "Two", _objective, 2, 10), NewAgent(), Ct)).Status);

        var capped = await service.CreateAsync(new IntakeCreateRequest(project, gcId, "Three", _objective, 2, 10), NewAgent(), Ct);
        var other = await service.CreateAsync(new IntakeCreateRequest(project, gcId, "Three", "roadmap/objectives/other.md", 2, 10), NewAgent(), Ct);

        Assert.Equal(IntakeCreateStatus.ObjectiveCap, capped.Status);
        Assert.Equal(IntakeCreateStatus.Created, other.Status);
    }

    [Fact]
    public async Task The_board_stops_at_its_cap_and_counts_only_agent_created_cards()
    {
        SkipWithoutDatabase();
        var (gcId, messageId) = await db.CreateGcWithMessageAsync();
        var project = Guid.CreateVersion7();
        var service = NewService();
        // An owner's pin is not an agent-created card, so it does not use the cap.
        await service.CreateFromMessageAsync(project, gcId, messageId, "Owner card", new TaskActor(TaskActorKind.Owner, Guid.CreateVersion7()), Ct);
        Assert.Equal(IntakeCreateStatus.Created, (await service.CreateAsync(new IntakeCreateRequest(project, gcId, "One", null, 10, 1), NewAgent(), Ct)).Status);

        var capped = await service.CreateAsync(new IntakeCreateRequest(project, gcId, "Two", null, 10, 1), NewAgent(), Ct);

        Assert.Equal(IntakeCreateStatus.ProjectCap, capped.Status);
    }

    [Fact]
    public async Task An_unknown_gc_creates_nothing()
    {
        SkipWithoutDatabase();
        var project = Guid.CreateVersion7();

        var result = await NewService().CreateAsync(new IntakeCreateRequest(project, Guid.CreateVersion7(), "Orphan", null, 5, 5), NewAgent(), Ct);

        Assert.Equal(IntakeCreateStatus.UnknownGc, result.Status);
        await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM tasks WHERE project_id = $1");
        cmd.Parameters.AddWithValue(project);
        Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync(Ct))!);
    }
}
