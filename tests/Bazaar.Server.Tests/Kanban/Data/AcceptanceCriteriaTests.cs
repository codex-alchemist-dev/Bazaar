using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.Tests.Souls;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Kanban.Data;

/// <summary>
/// Acceptance criteria with verifier-only pass flags and the Review to Done guard, on real PostgreSQL (doc 12, "Acceptance contract and
/// verifier-only pass flags", PROPOSED). The <c>check_runs</c> table belongs to the coding store, so these tests create the two columns the
/// task service reads (<c>id</c>, <c>verdict</c>); the real table has the same names.
/// </summary>
public sealed class AcceptanceCriteriaTests(KanbanDb db) : IClassFixture<KanbanDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TaskActor _owner = new(TaskActorKind.Owner, Guid.CreateVersion7());
    private static readonly TaskActor _system = TaskActor.SystemActor;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private TaskService NewService(bool acceptanceRequired = false) =>
        RyuseiFudaPostgresFactory.CreateTaskService(db.DataSource, SoulDb.Shared, new TaskServiceOptions { AcceptanceRequired = acceptanceRequired });

    private static AcceptanceCriterionSpec Spec(string text, AcceptanceVerifier by = AcceptanceVerifier.Gate) => new(text, ["run it", "see it pass"], by);

    private async Task<(Guid ProjectId, Guid GcId)> NewBoardAsync()
    {
        var (gcId, _) = await db.CreateGcWithMessageAsync();
        return (Guid.CreateVersion7(), gcId);
    }

    private async Task<Guid> AddTaskAsync((Guid ProjectId, Guid GcId) board, TaskState state, Guid? assignee = null)
    {
        var id = Guid.CreateVersion7();
        await using var conn = await db.DataSource.OpenConnectionAsync(Ct);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await new TaskRepository(db.DataSource).InsertAsync(tx, new NewTask(id, board.ProjectId, "Task", state, assignee, TaskGate.None, board.GcId, null, null), Ct);
        await tx.CommitAsync(Ct);
        return id;
    }

    private async Task SetStateAsync(Guid taskId, TaskState state)
    {
        await using var cmd = db.DataSource.CreateCommand("UPDATE tasks SET state = $2, version = version + 1 WHERE id = $1");
        cmd.Parameters.AddWithValue(taskId);
        cmd.Parameters.AddWithValue(KanbanText.ToSql(state));
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    private async Task LinkPrAsync(Guid taskId, string reference)
    {
        await using var conn = await db.DataSource.OpenConnectionAsync(Ct);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await new TaskLinkRepository(db.DataSource).InsertAsync(tx, new TaskLink(taskId, TaskLinkKind.Pr, reference), Ct);
        await tx.CommitAsync(Ct);
    }

    private async Task<Guid> RecordCheckRunAsync(string verdict)
    {
        await using (var create = db.DataSource.CreateCommand("CREATE TABLE IF NOT EXISTS check_runs (id uuid PRIMARY KEY, verdict text NULL)"))
        {
            await create.ExecuteNonQueryAsync(Ct);
        }

        var id = Guid.CreateVersion7();
        await using var cmd = db.DataSource.CreateCommand("INSERT INTO check_runs (id, verdict) VALUES ($1, $2)");
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(verdict);
        await cmd.ExecuteNonQueryAsync(Ct);
        return id;
    }

    private async Task<long> EventCountAsync(Guid taskId, string kind)
    {
        await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM task_events WHERE task_id = $1 AND kind = $2");
        cmd.Parameters.AddWithValue(taskId);
        cmd.Parameters.AddWithValue(kind);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private async Task<TaskRecord> ReadAsync(Guid id) => (await new TaskRepository(db.DataSource).GetAsync(id, Ct))!;

    [Fact]
    public async Task The_planner_writes_the_list_before_work_starts_and_the_assignee_cannot()
    {
        SkipWithoutDatabase();
        var board = await NewBoardAsync();
        var assignee = new TaskActor(TaskActorKind.Agent, Guid.CreateVersion7());
        var planner = new TaskActor(TaskActorKind.Agent, Guid.CreateVersion7());
        var task = await AddTaskAsync(board, TaskState.Ready, assignee.Id);
        var service = NewService();

        Assert.Equal(AddCriteriaStatus.NotAuthorised, (await service.AddAcceptanceCriteriaAsync(task, [Spec("a")], assignee, Ct)).Status);
        Assert.Equal(AddCriteriaStatus.Invalid, (await service.AddAcceptanceCriteriaAsync(task, [], _owner, Ct)).Status);
        Assert.Equal(AddCriteriaStatus.Invalid, (await service.AddAcceptanceCriteriaAsync(task, [Spec("  ")], _owner, Ct)).Status);

        var added = await service.AddAcceptanceCriteriaAsync(task, [Spec("builds"), Spec("reads well", AcceptanceVerifier.Reviewer)], planner, Ct);
        Assert.Equal(AddCriteriaStatus.Added, added.Status);
        Assert.Equal(2, added.CriterionIds.Count);
        Assert.Equal(1, await EventCountAsync(task, TaskEventKinds.CriteriaAdded));

        var list = await service.GetAcceptanceCriteriaAsync(task, Ct);
        Assert.Equal(["builds", "reads well"], list.Select(c => c.Text));
        Assert.All(list, c => Assert.False(c.Passes));

        await SetStateAsync(task, TaskState.InProgress);
        Assert.Equal(AddCriteriaStatus.WorkStarted, (await service.AddAcceptanceCriteriaAsync(task, [Spec("late")], _owner, Ct)).Status);
    }

    [Fact]
    public async Task A_stored_criterion_cannot_be_edited_or_deleted_even_by_sql()
    {
        SkipWithoutDatabase();
        var board = await NewBoardAsync();
        var task = await AddTaskAsync(board, TaskState.Ready);
        await NewService().AddAcceptanceCriteriaAsync(task, [Spec("fixed")], _owner, Ct);

        await using var update = db.DataSource.CreateCommand("UPDATE task_criteria SET position = position + 100 WHERE task_id = $1");
        update.Parameters.AddWithValue(task);
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => update.ExecuteNonQueryAsync(Ct));
        Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);
        await using var delete = db.DataSource.CreateCommand("DELETE FROM task_criteria WHERE task_id = $1");
        delete.Parameters.AddWithValue(task);
        await Assert.ThrowsAnyAsync<Exception>(() => delete.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task Review_to_done_is_refused_until_every_criterion_has_a_pass_from_the_verifier_or_a_reviewer()
    {
        SkipWithoutDatabase();
        var board = await NewBoardAsync();
        var assignee = new TaskActor(TaskActorKind.Agent, Guid.CreateVersion7());
        var task = await AddTaskAsync(board, TaskState.Ready, assignee.Id);
        var service = NewService();
        var ids = (await service.AddAcceptanceCriteriaAsync(task, [Spec("builds"), Spec("reads well", AcceptanceVerifier.Reviewer)], _owner, Ct)).CriterionIds;
        await SetStateAsync(task, TaskState.Review);
        var version = (await ReadAsync(task)).Version;

        var refused = await service.TransitionAsync(task, TaskState.Done, _owner, null, version, Ct);
        Assert.Equal(TransitionStatus.Refused, refused.Status);
        Assert.Equal(TransitionOutcome.CriteriaUnpassed, refused.Outcome);

        var run = await RecordCheckRunAsync("pass");
        Assert.Equal(CriterionPassStatus.Passed, (await service.RecordCriterionPassAsync(task, ids[0], _system, run, Ct)).Status);
        var stillRefused = await service.TransitionAsync(task, TaskState.Done, _owner, null, version, Ct);
        Assert.Equal(TransitionOutcome.CriteriaUnpassed, stillRefused.Outcome);

        Assert.Equal(CriterionPassStatus.Passed, (await service.RecordCriterionPassAsync(task, ids[1], _owner, null, Ct)).Status);
        var done = await service.TransitionAsync(task, TaskState.Done, _owner, null, version, Ct);
        Assert.Equal(TransitionStatus.Applied, done.Status);
        Assert.Equal(2, await EventCountAsync(task, TaskEventKinds.CriterionPassed));
    }

    [Fact]
    public async Task An_agents_own_word_never_sets_a_pass_and_the_verifier_needs_a_recorded_passing_run()
    {
        SkipWithoutDatabase();
        var board = await NewBoardAsync();
        var assignee = new TaskActor(TaskActorKind.Agent, Guid.CreateVersion7());
        var stranger = new TaskActor(TaskActorKind.Agent, Guid.CreateVersion7());
        var task = await AddTaskAsync(board, TaskState.Ready, assignee.Id);
        var service = NewService();
        var id = (await service.AddAcceptanceCriteriaAsync(task, [Spec("builds")], _owner, Ct)).CriterionIds[0];
        await SetStateAsync(task, TaskState.InProgress);

        Assert.Equal(CriterionPassStatus.NotAuthorised, (await service.RecordCriterionPassAsync(task, id, assignee, null, Ct)).Status);
        Assert.Equal(CriterionPassStatus.NotAuthorised, (await service.RecordCriterionPassAsync(task, id, stranger, null, Ct)).Status);

        // The system actor needs a check run that exists and passed. A made-up id, a failed run and no run are all refused.
        Assert.Equal(CriterionPassStatus.CheckRunNotPassing, (await service.RecordCriterionPassAsync(task, id, _system, Guid.NewGuid(), Ct)).Status);
        Assert.Equal(CriterionPassStatus.CheckRunNotPassing, (await service.RecordCriterionPassAsync(task, id, _system, await RecordCheckRunAsync("fail"), Ct)).Status);
        Assert.Equal(CriterionPassStatus.CheckRunNotPassing, (await service.RecordCriterionPassAsync(task, id, _system, null, Ct)).Status);
        Assert.Equal(0, await EventCountAsync(task, TaskEventKinds.CriterionPassed));

        // SQL cannot forge a verifier pass without a run, or a reviewer pass with one.
        await using var forged = db.DataSource.CreateCommand("INSERT INTO task_criterion_passes (criterion_id, task_id, passed_by) VALUES ($1, $2, 'system')");
        forged.Parameters.AddWithValue(id);
        forged.Parameters.AddWithValue(task);
        await Assert.ThrowsAnyAsync<Exception>(() => forged.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task A_named_reviewer_is_the_agent_that_recorded_the_review_approval_and_never_the_assignee()
    {
        SkipWithoutDatabase();
        var board = await NewBoardAsync();
        var assignee = new TaskActor(TaskActorKind.Agent, Guid.CreateVersion7());
        var reviewer = new TaskActor(TaskActorKind.Agent, Guid.CreateVersion7());
        var task = await AddTaskAsync(board, TaskState.Ready, assignee.Id);
        var service = NewService();
        var id = (await service.AddAcceptanceCriteriaAsync(task, [Spec("reads well", AcceptanceVerifier.Reviewer)], _owner, Ct)).CriterionIds[0];
        await SetStateAsync(task, TaskState.Review);

        Assert.Equal(CriterionPassStatus.NotAuthorised, (await service.RecordCriterionPassAsync(task, id, reviewer, null, Ct)).Status);
        Assert.Equal(TransitionStatus.Applied, (await service.RecordReviewApprovalAsync(task, reviewer, Ct)).Status);
        Assert.Equal(CriterionPassStatus.Passed, (await service.RecordCriterionPassAsync(task, id, reviewer, null, Ct)).Status);
        Assert.Equal(CriterionPassStatus.AlreadyPassed, (await service.RecordCriterionPassAsync(task, id, reviewer, null, Ct)).Status);
        Assert.Equal(1, await EventCountAsync(task, TaskEventKinds.CriterionPassed));
    }

    [Fact]
    public async Task A_task_without_a_list_keeps_the_old_guard_unless_the_project_requires_one()
    {
        SkipWithoutDatabase();
        var board = await NewBoardAsync();
        var plain = await AddTaskAsync(board, TaskState.Review);
        var strict = await AddTaskAsync(board, TaskState.Review);

        Assert.Equal(TransitionStatus.Applied, (await NewService().TransitionAsync(plain, TaskState.Done, _owner, null, 1, Ct)).Status);
        var refused = await NewService(acceptanceRequired: true).TransitionAsync(strict, TaskState.Done, _owner, null, 1, Ct);
        Assert.Equal(TransitionOutcome.CriteriaUnpassed, refused.Outcome);
    }

    [Fact]
    public async Task The_verifier_sets_only_the_gate_criteria_of_the_linked_task_and_only_for_a_passing_run()
    {
        SkipWithoutDatabase();
        var board = await NewBoardAsync();
        var task = await AddTaskAsync(board, TaskState.Ready);
        var other = await AddTaskAsync(board, TaskState.Ready);
        var service = NewService();
        await service.AddAcceptanceCriteriaAsync(task, [Spec("builds"), Spec("reads well", AcceptanceVerifier.Reviewer)], _owner, Ct);
        await service.AddAcceptanceCriteriaAsync(other, [Spec("builds")], _owner, Ct);
        await SetStateAsync(task, TaskState.InProgress);
        await SetStateAsync(other, TaskState.InProgress);
        const string pr = "codex-alchemist-dev/Bazaar#4242";
        await LinkPrAsync(task, pr);

        var failed = await service.RecordCheckRunAsync(new VerifiedCheckRun(pr, await RecordCheckRunAsync("fail"), "fail"), Ct);
        Assert.Equal(0, failed.CriteriaPassed);
        // A verdict the caller claims as pass, with no recorded passing run behind it, sets nothing either.
        var claimed = await service.RecordCheckRunAsync(new VerifiedCheckRun(pr, Guid.NewGuid(), "pass"), Ct);
        Assert.Equal(0, claimed.CriteriaPassed);

        var run = await RecordCheckRunAsync("pass");
        var passed = await service.RecordCheckRunAsync(new VerifiedCheckRun(pr, run, "pass"), Ct);
        Assert.Equal(new AcceptanceVerdictResult(1, 1), passed);
        var again = await service.RecordCheckRunAsync(new VerifiedCheckRun(pr, run, "pass"), Ct);
        Assert.Equal(0, again.CriteriaPassed);

        var list = await service.GetAcceptanceCriteriaAsync(task, Ct);
        Assert.True(list[0].Passes);
        Assert.Equal(run, list[0].CheckRunId);
        Assert.Equal("system", list[0].PassedBy);
        Assert.False(list[1].Passes);
        Assert.False((await service.GetAcceptanceCriteriaAsync(other, Ct))[0].Passes);
    }

    [Fact]
    public async Task At_ten_times_the_load_no_task_reaches_done_with_an_unpassed_criterion()
    {
        SkipWithoutDatabase();
        // 200 tasks (10 times the 20 a busy board holds), 5 criteria each. For every task the verifier's pass, three reviewer passes
        // and two owner Done attempts race. A Done is allowed only after all five passes, so the invariant is checked on the rows, not on timing.
        const int tasks = 200;
        const int criteria = 5;
        var board = await NewBoardAsync();
        var service = NewService();
        var run = await RecordCheckRunAsync("pass");
        var reviewer = new TaskActor(TaskActorKind.Agent, Guid.CreateVersion7());
        var ids = new List<(Guid Task, string Pr, IReadOnlyList<Guid> Criteria)>();
        for (var i = 0; i < tasks; i++)
        {
            var assignee = Guid.CreateVersion7();
            var task = await AddTaskAsync(board, TaskState.Ready, assignee);
            var added = await service.AddAcceptanceCriteriaAsync(task,
                [.. Enumerable.Range(0, criteria).Select(n => Spec($"c{n}", n < 2 ? AcceptanceVerifier.Gate : AcceptanceVerifier.Reviewer))], _owner, Ct);
            Assert.Equal(AddCriteriaStatus.Added, added.Status);
            var pr = $"codex-alchemist-dev/load#{i + 1}";
            await LinkPrAsync(task, pr);
            await SetStateAsync(task, TaskState.Review);
            await service.RecordReviewApprovalAsync(task, reviewer, Ct);
            ids.Add((task, pr, added.CriterionIds));
        }

        var doneApplied = 0;
        await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = 24, CancellationToken = Ct }, async (item, ct) =>
        {
            var work = new List<Task>
            {
                service.RecordCheckRunAsync(new VerifiedCheckRun(item.Pr, run, "pass"), ct),
                service.RecordCheckRunAsync(new VerifiedCheckRun(item.Pr, run, "pass"), ct),
            };
            for (var n = 2; n < criteria; n++)
            {
                work.Add(service.RecordCriterionPassAsync(item.Task, item.Criteria[n], reviewer, null, ct));
            }

            for (var attempt = 0; attempt < 2; attempt++)
            {
                work.Add(Task.Run(async () =>
                {
                    var version = (await service.GetTaskAsync(item.Task, ct))!.Version;
                    var result = await service.TransitionAsync(item.Task, TaskState.Done, _owner, null, version, ct);
                    if (result.Status == TransitionStatus.Applied)
                    {
                        Interlocked.Increment(ref doneApplied);
                    }
                }, ct));
            }

            await Task.WhenAll(work);
        });

        // Every task is Done only with all five passes, each pass exists exactly once, and the events match the passes.
        await using var bad = db.DataSource.CreateCommand(
            """
            SELECT count(*) FROM tasks t
            WHERE t.project_id = $1 AND t.state = 'done'
              AND (SELECT count(*) FROM task_criteria c WHERE c.task_id = t.id)
                  <> (SELECT count(*) FROM task_criterion_passes p WHERE p.task_id = t.id)
            """);
        bad.Parameters.AddWithValue(board.ProjectId);
        Assert.Equal(0, (long)(await bad.ExecuteScalarAsync(Ct))!);

        await using var counts = db.DataSource.CreateCommand(
            """
            SELECT (SELECT count(*) FROM task_criterion_passes p JOIN tasks t ON t.id = p.task_id WHERE t.project_id = $1),
                   (SELECT count(*) FROM task_events e JOIN tasks t ON t.id = e.task_id WHERE t.project_id = $1 AND e.kind = 'task.criterion_passed'),
                   (SELECT count(*) FROM tasks WHERE project_id = $1 AND state = 'done')
            """);
        counts.Parameters.AddWithValue(board.ProjectId);
        await using var reader = await counts.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal(reader.GetInt64(0), reader.GetInt64(1));
        Assert.Equal(reader.GetInt64(2), doneApplied);
        Assert.True(reader.GetInt64(0) <= tasks * criteria);
        // The passes were all issued, so every task ends Done or, when the Done attempts ran first, still in Review with passes complete.
        Assert.Equal(tasks * criteria, reader.GetInt64(0));
    }
}
