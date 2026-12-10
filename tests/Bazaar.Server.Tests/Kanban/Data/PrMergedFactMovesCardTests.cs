using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.RyuseiFuda.PrDone;
using Bazaar.Server.Git;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Kanban.Data;

/// <summary>
/// The forge fact to Done chain on real PostgreSQL (doc 12, "Merged-PR consumer module"): a <see cref="PrMerged"/> fact reaches the
/// <see cref="PrDoneForgeFactObserver"/>, which moves the Review card linked to the pull request to Done with the merge flag set.
/// </summary>
public sealed class PrMergedFactMovesCardTests(KanbanDb db) : IClassFixture<KanbanDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private async Task<Guid> ReviewCardLinkedToAsync(string pr)
    {
        var (gcId, _) = await db.CreateGcWithMessageAsync();
        var id = Guid.CreateVersion7();
        await using var conn = await db.DataSource.OpenConnectionAsync(Ct);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await new TaskRepository(db.DataSource).InsertAsync(tx,
            new NewTask(id, Guid.CreateVersion7(), "Fix add", TaskState.Review, null, TaskGate.None, gcId, null, null), Ct);
        await new TaskLinkRepository(db.DataSource).InsertAsync(tx, new TaskLink(id, TaskLinkKind.Pr, pr), Ct);
        await tx.CommitAsync(Ct);
        return id;
    }

    private async Task<TaskState> StateAsync(Guid id) => (await new TaskRepository(db.DataSource).GetAsync(id, Ct))!.State;

    private PrDoneForgeFactObserver Observer()
    {
        var service = RyuseiFudaPostgresFactory.CreateTaskService(db.DataSource, Bazaar.Server.Tests.Souls.SoulDb.Shared);
        return new PrDoneForgeFactObserver(new TaskServiceMergedPrCardMover(() => service));
    }

    [Fact]
    public async Task A_merged_fact_moves_the_linked_review_card_to_done_and_a_replay_changes_nothing()
    {
        SkipWithoutDatabase();
        var card = await ReviewCardLinkedToAsync("acme/sample#101");
        var observer = Observer();
        var fact = new PrMerged("github", "acme/sample", 101, DateTimeOffset.UtcNow, "fix(add)", "bot", DateTimeOffset.UtcNow);

        await observer.OnPrFactAsync(fact, Ct);
        Assert.Equal(TaskState.Done, await StateAsync(card));

        await observer.OnPrFactAsync(fact, Ct);
        Assert.Equal(TaskState.Done, await StateAsync(card));
    }

    [Fact]
    public async Task A_fact_for_another_pull_request_leaves_the_card_in_review()
    {
        SkipWithoutDatabase();
        var card = await ReviewCardLinkedToAsync("acme/sample#102");

        await Observer().OnPrFactAsync(new PrMerged("github", "acme/sample", 103, DateTimeOffset.UtcNow, "t", "bot", DateTimeOffset.UtcNow), Ct);

        Assert.Equal(TaskState.Review, await StateAsync(card));
    }
}
