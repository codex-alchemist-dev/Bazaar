using Cdax.Core;

namespace Bazaar.Server.Narrative.Postgres.Tests;

/// <summary>A store under test and whatever backs it. Disposing the handle drops the backing state.</summary>
public sealed class StoreHandle(INarrativeStore store, Func<ValueTask> dispose) : IAsyncDisposable
{
    public INarrativeStore Store { get; } = store;

    public ValueTask DisposeAsync() => dispose();
}

/// <summary>
/// The behaviour every narrative store must show (doc 76 section 8.4). The in-process store and the Postgres store both run these tests,
/// so the two cannot drift apart. The interface has no update and no delete, so there is nothing to test for either.
/// </summary>
public abstract class NarrativeStoreContract
{
    protected static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    protected static readonly Principal Owner = Principal.User("owner");

    protected abstract Task<StoreHandle> OpenAsync(CancellationToken ct);

    public static NarrativeEvent Event(string stage, DateTimeOffset at, string subjectId = "t-1", NarrativeLinks? links = null, Principal? by = null) => new(
        Guid.NewGuid(), "kanban_task", subjectId, stage, "line for " + stage, new Dictionary<string, string> { ["fields"] = "3" }, by ?? Owner, at,
        links ?? NarrativeLinks.None);

    protected static async Task<List<NarrativeEvent>> ReadAsync(INarrativeStore store, string kind, string id, CancellationToken ct)
    {
        var list = new List<NarrativeEvent>();
        await foreach (var evt in store.ReadAsync(kind, id, ct))
        {
            list.Add(evt);
        }

        return list;
    }

    [Fact]
    public async Task An_event_round_trips_with_its_detail_actor_and_links()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var links = new NarrativeLinks(GcSeq: 42, AuditSeq: 7, CommitSha: "abc123", ReimportSession: Guid.NewGuid());
        var evt = Event("reimport.diffed", T0, links: links, by: Principal.Agent("charles")) with
        {
            Detail = new Dictionary<string, string> { ["sheet"] = "X \"quoted\" é", ["empty"] = string.Empty },
        };
        await h.Store.AppendAsync(evt, ct);

        var read = Assert.Single(await ReadAsync(h.Store, "kanban_task", "t-1", ct));

        Assert.Equal(evt.EventId, read.EventId);
        Assert.Equal(("kanban_task", "t-1", "reimport.diffed", "line for reimport.diffed"), (read.SubjectKind, read.SubjectId, read.Stage, read.Summary));
        Assert.Equal(Principal.Agent("charles"), read.TriggeredBy);
        Assert.Equal(T0, read.OccurredAt);
        Assert.Equal(links, read.Links);
        Assert.Equal("X \"quoted\" é", read.Detail["sheet"]);
        Assert.Equal(string.Empty, read.Detail["empty"]);
    }

    [Fact]
    public async Task A_line_without_links_reads_back_without_links()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        await h.Store.AppendAsync(Event("reimport.commit", T0), ct);

        var read = Assert.Single(await ReadAsync(h.Store, "kanban_task", "t-1", ct));

        Assert.Equal(NarrativeLinks.None, read.Links);
    }

    [Fact]
    public async Task Lines_read_back_in_time_order_for_their_own_subject_only()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        await h.Store.AppendAsync(Event("late", T0.AddHours(2)), ct);
        await h.Store.AppendAsync(Event("early", T0), ct);
        await h.Store.AppendAsync(Event("middle", T0.AddHours(1)), ct);
        await h.Store.AppendAsync(Event("other", T0, subjectId: "t-2"), ct);

        var read = await ReadAsync(h.Store, "kanban_task", "t-1", ct);

        Assert.Equal(["early", "middle", "late"], read.Select(e => e.Stage));
        Assert.Equal(["other"], (await ReadAsync(h.Store, "kanban_task", "t-2", ct)).Select(e => e.Stage));
        Assert.Empty(await ReadAsync(h.Store, "gc_message", "t-1", ct));
    }

    [Fact]
    public async Task A_correction_is_a_new_line_and_the_first_stays()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        await h.Store.AppendAsync(Event("reimport.commit", T0), ct);

        await h.Store.AppendAsync(Event("reimport.commit", T0.AddMinutes(1)) with { Summary = "corrected" }, ct);

        var read = await ReadAsync(h.Store, "kanban_task", "t-1", ct);
        Assert.Equal(["line for reimport.commit", "corrected"], read.Select(e => e.Summary));
    }
}
