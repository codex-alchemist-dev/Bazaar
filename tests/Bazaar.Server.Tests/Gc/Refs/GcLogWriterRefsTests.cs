using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Refs;
using Bazaar.Server.Gc.Write;
using Npgsql;

namespace Bazaar.Server.Tests.Gc.Refs;

/// <summary>Attachments are written by the log writer in the transaction of the message event, and read back on every stream read (doc 01 "References in one transaction", doc 02 wire 1.6).</summary>
public sealed class GcLogWriterRefsTests(GcDb db) : IClassFixture<GcDb>
{
    private static readonly Guid _author = Guid.CreateVersion7();

    private static MessageBody Body(string text) => new(Encoding.UTF8.GetBytes(text), PlaintextGcBodyCodec.PlaintextKeyId);

    private static AppendRequest Message(Guid gc, string key, params AppendRef[] refs) =>
        new(gc, GcEventKinds.Message, AuthorKind.Human, _author, SourceTrust.MemberHuman, key) { Message = Body("hello " + key), Refs = refs };

    private GcLogWriter Writer(bool sealing = true) =>
        new(db.DataSource, new RecordingNotifier(), sealer: sealing ? EntryRefSealTests.NewSealer() : null);

    private async Task<long> RefCountAsync(Guid gc)
    {
        await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM entry_ref WHERE gc_id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gc });
        return (long)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task Refs_are_written_with_the_message_at_its_seq_and_sealed()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var sealer = EntryRefSealTests.NewSealer();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier(), sealer: sealer);

        var result = await writer.AppendAsync(Message(gc, "k1",
            new AppendRef("blob", new string('a', 64), """{"mediaType":"image/png","size":7}"""),
            new AppendRef("pr", "https://example.test/pr/1", "{}")), ct);

        var store = new EntryRefStore(db.DataSource, sealer);
        var rows = await store.GetForMessageAsync(gc, result.Seq, ct);
        Assert.Equal(["blob", "pr"], rows.Select(r => r.RefKind));
        Assert.Equal("""{"mediaType":"image/png","size":7}""", rows[0].SnapshotJson);
    }

    [Fact]
    public async Task A_repeated_key_writes_no_second_set()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var writer = Writer();
        var request = Message(gc, "same", new AppendRef("task", Guid.NewGuid().ToString("D"), """{"title":"t","state":"ready"}"""));

        var first = await writer.AppendAsync(request, ct);
        var second = await writer.AppendAsync(request, ct);

        Assert.True(second.Duplicate);
        Assert.Equal(first.Seq, second.Seq);
        Assert.Equal(1, await RefCountAsync(gc));
    }

    [Fact]
    public async Task A_failed_append_leaves_neither_message_nor_refs()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var writer = Writer();

        // A reply to nothing is not what fails here; an invalid snapshot is: the JSON is parsed for its media type and the whole append is refused.
        await Assert.ThrowsAnyAsync<Exception>(() => writer.AppendAsync(Message(gc, "bad", new AppendRef("gc", "x", "not json")), ct));

        Assert.Equal(0, await RefCountAsync(gc));
        await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM gc_event WHERE gc_id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gc });
        Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync(ct))!);
    }

    [Fact]
    public async Task Refs_are_refused_on_an_edit_unknown_kind_duplicate_long_id_empty_snapshot_over_cap_and_without_a_sealer()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var writer = Writer();

        var edit = new AppendRequest(gc, GcEventKinds.MessageEdit, AuthorKind.Human, _author, SourceTrust.MemberHuman, "e")
        {
            Message = Body("edit"),
            MessageId = Guid.NewGuid(),
            Version = 2,
            Refs = [new AppendRef("pr", "https://x.test/1", "{}")],
        };
        await Assert.ThrowsAsync<ArgumentException>(() => writer.AppendAsync(edit, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.AppendAsync(Message(gc, "a", new AppendRef("nope", "1", "{}")), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.AppendAsync(Message(gc, "b", new AppendRef("gc", "1", "{}"), new AppendRef("gc", "1", "{}")), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.AppendAsync(Message(gc, "c", new AppendRef("gc", new string('x', 301), "{}")), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.AppendAsync(Message(gc, "d", new AppendRef("gc", "1", " ")), ct));
        var many = Enumerable.Range(0, 21).Select(i => new AppendRef("gc", "g" + i, "{}")).ToArray();
        await Assert.ThrowsAsync<ArgumentException>(() => writer.AppendAsync(Message(gc, "e", many), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Writer(sealing: false).AppendAsync(Message(gc, "f", new AppendRef("gc", "1", "{}")), ct));

        Assert.Equal(0, await RefCountAsync(gc));
    }

    [Fact]
    public async Task Every_read_path_carries_refs_keyed_by_the_messages_first_seq()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var sealer = EntryRefSealTests.NewSealer();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier(), sealer: sealer);
        var plain = await writer.AppendAsync(Message(gc, "p"), ct);
        var withRefs = await writer.AppendAsync(Message(gc, "r",
            new AppendRef("pr", "https://example.test/pr/2", "{}"),
            new AppendRef("task", "00000000-0000-0000-0000-000000000001", """{"title":"T","state":"review"}""")), ct);
        var source = new PgGcStreamSource(db.DataSource, new PlaintextGcBodyCodec(), refs: new EntryRefStore(db.DataSource, sealer));

        var tail = await source.ReadTailAsync(gc, 10, ct);
        var read = await source.ReadAsync(gc, after: 0, editAfter: 0, afterEv: 0, limit: 10, ct);
        var history = await source.ReadHistoryAsync(gc, before: 100, limit: 10, ct);

        foreach (var items in new[] { tail, read, history.Items })
        {
            Assert.Null(items.Single(m => m.N == plain.Seq).Refs);
            var refs = items.Single(m => m.N == withRefs.Seq).Refs;
            Assert.NotNull(refs);
            Assert.Equal(["pr", "task"], refs.Select(r => r.Kind));
            Assert.Equal("""{"title":"T","state":"review"}""", refs[1].Snapshot);
        }

        // Without a ref source the field stays null.
        var bare = await new PgGcStreamSource(db.DataSource, new PlaintextGcBodyCodec()).ReadTailAsync(gc, 10, ct);
        Assert.All(bare, m => Assert.Null(m.Refs));
    }
}
