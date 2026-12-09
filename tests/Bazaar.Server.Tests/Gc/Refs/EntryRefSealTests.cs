using System.Text;
using Bazaar.Contracts.Graph;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Refs;
using Bazaar.Server.Identity.Kek;
using Npgsql;

namespace Bazaar.Server.Tests.Gc.Refs;

/// <summary>entry_ref.snapshot is sealed (doc 63 section 9, class A) with its media type in a plain column (class E); old plain rows stay readable.</summary>
public sealed class EntryRefSealTests(GcDb db) : IClassFixture<GcDb>
{
    private const string _canary = "CANARY-entry-ref-snapshot-5521";
    private static readonly string _imageSnapshot = $$"""{"mediaType": "image/png", "name": "{{_canary}}"}""";

    internal static ColumnSealer NewSealer() =>
        new(new InMemoryColumnDekStore(FileKekProvider.Open(Path.Combine(Path.GetTempPath(), "entry-ref-seal-" + Guid.NewGuid().ToString("N"), "kek.bin"))));

    private async Task<(string? Plain, byte[]? Ct, byte[]? Nonce, Guid? KeyId, string? MediaType)> RawAsync(Guid gc, string refId)
    {
        await using var cmd = db.DataSource.CreateCommand("SELECT snapshot::text, snapshot_ct, snapshot_nonce, snapshot_key_id, media_type FROM entry_ref WHERE gc_id = $1 AND ref_id = $2");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gc });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = refId });
        await using var r = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await r.ReadAsync(TestContext.Current.CancellationToken));
        return (
            r.IsDBNull(0) ? null : r.GetString(0),
            r.IsDBNull(1) ? null : r.GetFieldValue<byte[]>(1),
            r.IsDBNull(2) ? null : r.GetFieldValue<byte[]>(2),
            r.IsDBNull(3) ? null : r.GetGuid(3),
            r.IsDBNull(4) ? null : r.GetString(4));
    }

    private async Task InsertPlainAsync(Guid gc, long seq, string kind, string refId, string snapshot)
    {
        // A row as written before migration gc/0010: plain snapshot, no media_type.
        await using var cmd = db.DataSource.CreateCommand("INSERT INTO entry_ref (gc_id, seq, ref_kind, ref_id, snapshot) VALUES ($1, $2, $3, $4, $5::jsonb)");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gc });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = seq });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kind });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = refId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = snapshot });
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_new_snapshot_is_ciphertext_with_the_media_type_beside_it_and_round_trips()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var store = new EntryRefStore(db.DataSource, NewSealer());

        await store.InsertAsync(new EntryRef(gc, 1, EntryRefKinds.Blob, "hash-1", _imageSnapshot), ct);

        var raw = await RawAsync(gc, "hash-1");
        Assert.Null(raw.Plain);
        Assert.NotNull(raw.Nonce);
        Assert.NotNull(raw.KeyId);
        Assert.Equal("image/png", raw.MediaType);
        Assert.DoesNotContain(_canary, Encoding.Latin1.GetString(raw.Ct!), StringComparison.Ordinal);
        Assert.DoesNotContain(_canary, raw.MediaType, StringComparison.Ordinal);

        var read = Assert.Single(await store.GetForMessageAsync(gc, 1, ct));
        Assert.Contains(_canary, read.SnapshotJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_snapshot_with_no_media_type_leaves_the_column_null()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var store = new EntryRefStore(db.DataSource, NewSealer());

        await store.InsertAsync(new EntryRef(gc, 1, EntryRefKinds.Pr, "o/r#1", """{"state": "open"}"""), ct);

        Assert.Null((await RawAsync(gc, "o/r#1")).MediaType);
    }

    [Fact]
    public async Task A_sealed_value_moved_to_another_row_fails_closed()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var sealer = NewSealer();
        var store = new EntryRefStore(db.DataSource, sealer);
        await store.InsertAsync(new EntryRef(gc, 1, EntryRefKinds.Blob, "hash-1", _imageSnapshot), ct);
        var raw = await RawAsync(gc, "hash-1");

        await using (var move = db.DataSource.CreateCommand("INSERT INTO entry_ref (gc_id, seq, ref_kind, ref_id, snapshot, snapshot_ct, snapshot_nonce, snapshot_key_id) VALUES ($1, 2, 'blob', 'hash-2', NULL, $2, $3, $4)"))
        {
            move.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gc });
            move.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = raw.Ct! });
            move.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = raw.Nonce! });
            move.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = raw.KeyId!.Value });
            await move.ExecuteNonQueryAsync(ct);
        }

        await Assert.ThrowsAsync<ColumnSealException>(() => store.GetForMessageAsync(gc, 2, ct));
    }

    [Fact]
    public async Task A_row_with_both_forms_or_a_partial_seal_is_refused_by_the_check()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();

        await using var both = db.DataSource.CreateCommand("INSERT INTO entry_ref (gc_id, seq, ref_kind, ref_id, snapshot, snapshot_ct) VALUES ($1, 1, 'pr', 'a', '{}', '\\x00')");
        both.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gc });
        var ex = await Assert.ThrowsAsync<PostgresException>(() => both.ExecuteNonQueryAsync(ct));
        Assert.Equal("23514", ex.SqlState);
    }

    [Fact]
    public async Task Plain_and_sealed_rows_read_side_by_side()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var store = new EntryRefStore(db.DataSource, NewSealer());
        await InsertPlainAsync(gc, 1, "pr", "old", """{"state": "open"}""");
        await store.InsertAsync(new EntryRef(gc, 1, EntryRefKinds.Task, "new", """{"column": "Ready"}"""), ct);

        var refs = await store.GetForMessageAsync(gc, 1, ct);

        Assert.Equal(2, refs.Count);
        Assert.Contains("open", refs.Single(r => r.RefId == "old").SnapshotJson, StringComparison.Ordinal);
        Assert.Contains("Ready", refs.Single(r => r.RefId == "new").SnapshotJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_reference_graph_classifies_by_media_type_on_sealed_and_old_plain_rows()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var store = new EntryRefStore(db.DataSource, NewSealer());
        await store.InsertAsync(new EntryRef(gc, 1, EntryRefKinds.Blob, "sealed-image", _imageSnapshot), ct);
        await store.InsertAsync(new EntryRef(gc, 1, EntryRefKinds.Blob, "sealed-pdf", """{"mediaType": "application/pdf"}"""), ct);
        await InsertPlainAsync(gc, 2, "blob", "plain-image", """{"mediaType": "image/jpeg"}""");

        var result = await new GcReferenceGraphContributor(db.DataSource).GetContributionAsync(new GraphViewer(true, null), ct);

        // The fixture is shared by the class, so only this GC's screenshots are compared.
        var gcId = gc.ToString("D");
        var screenshots = result.Edges.Where(e => e.Kind == GraphEdgeKind.Parent && e.To == gcId).Select(e => e.From).Order().ToArray();
        Assert.Equal(["plain-image", "sealed-image"], screenshots);
    }
}
