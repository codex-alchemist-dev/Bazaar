using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Write;

namespace Bazaar.Server.Tests.Gc;

/// <summary>Doc 01 C01: erasure appends a <c>system</c> tombstone to the log. One per GC the person wrote in, and a repeat run adds nothing.</summary>
public sealed class GcErasureTombstoneTests(GcDb db) : IClassFixture<GcDb>
{
    private static MessageBody Body(string text) => new(Encoding.UTF8.GetBytes(text), PlaintextGcBodyCodec.PlaintextKeyId);

    private static Task<AppendResult> PostAsync(GcLogWriter writer, Guid gc, Guid author, string key) =>
        writer.AppendAsync(
            new AppendRequest(gc, GcEventKinds.Message, AuthorKind.Human, author, SourceTrust.MemberHuman, key) { Message = Body("hello") },
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_system_tombstone_is_appended_to_each_gc_the_person_wrote_in_and_to_no_other()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var person = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var gcA = await db.CreateGcAsync();
        var gcB = await db.CreateGcAsync();
        var gcOther = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        await PostAsync(writer, gcA, person, "a1");
        await PostAsync(writer, gcA, person, "a2");
        await PostAsync(writer, gcB, person, "b1");
        await PostAsync(writer, gcOther, other, "o1");

        var result = await new PgGcErasureTombstoneWriter(db.DataSource, writer).AppendAsync(person, ct);

        Assert.Equal(new ErasureTombstoneResult(2, 0), result);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM gc_event WHERE gc_id = $1 AND kind = 'system' AND author_kind = 'system'", gcA));
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM gc_event WHERE gc_id = $1 AND kind = 'system' AND author_kind = 'system'", gcB));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM gc_event WHERE gc_id = $1 AND kind = 'system'", gcOther));
        var payload = await db.ScalarAsync<string>("SELECT payload::text FROM gc_event WHERE gc_id = $1 AND kind = 'system'", gcA);
        Assert.Contains(PgGcErasureTombstoneWriter.PayloadType, payload, StringComparison.Ordinal);
        Assert.Contains(person.ToString("D"), payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_repeat_run_appends_nothing_new()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var person = Guid.CreateVersion7();
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        await PostAsync(writer, gc, person, "a1");
        var tombstones = new PgGcErasureTombstoneWriter(db.DataSource, writer);

        await tombstones.AppendAsync(person, ct);
        await tombstones.AppendAsync(person, ct);

        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM gc_event WHERE gc_id = $1 AND kind = 'system'", gc));
    }

    [Fact]
    public async Task An_archived_gc_is_counted_as_skipped_and_does_not_stop_the_others()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var person = Guid.CreateVersion7();
        var live = await db.CreateGcAsync();
        var archived = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        await PostAsync(writer, live, person, "l1");
        await PostAsync(writer, archived, person, "r1");
        await db.ScalarAsync<object?>("UPDATE gc SET archived_at = now() WHERE gc_id = $1 RETURNING NULL::int", archived);

        var result = await new PgGcErasureTombstoneWriter(db.DataSource, writer).AppendAsync(person, ct);

        Assert.Equal(new ErasureTombstoneResult(1, 1), result);
    }

    [Fact]
    public void The_tombstone_request_is_a_system_event_with_a_per_person_idempotency_key()
    {
        var person = Guid.NewGuid();

        var request = PgGcErasureTombstoneWriter.Request(Guid.NewGuid(), person);

        Assert.Equal(GcEventKinds.System, request.Kind);
        Assert.Equal(AuthorKind.System, request.AuthorKind);
        Assert.Equal(SourceTrust.System, request.SourceTrust);
        Assert.Equal("erasure-tombstone:" + person.ToString("D"), request.ClientMsgId);
    }
}
