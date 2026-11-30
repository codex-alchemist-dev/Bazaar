using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Write;
using Npgsql;

namespace Bazaar.Server.Tests.Gc.Archive;

/// <summary>[PROPOSED] The writer sets and clears <c>archived_at</c> in the transaction of the system event that records it.</summary>
public sealed class GcArchiveChangeWriterTests(GcDb db) : IClassFixture<GcDb>
{
    private static readonly GcPrincipal _owner = new(Guid.Parse("aaaaaaaa-aaaa-7aaa-8aaa-aaaaaaaaaaaa"), PrincipalKind.Owner, "Owner");

    private GcLogWriter Writer() => new(db.DataSource, new RecordingNotifier());

    private static AppendRequest System(Guid gc, string key, GcArchiveChange? change) =>
        new(gc, GcEventKinds.System, AuthorKind.Owner, _owner.Id, SourceTrust.Owner, key)
        {
            PayloadJson = "{\"action\":\"x\"}",
            Archive = change,
        };

    private async Task<bool> IsArchivedAsync(Guid gc, CancellationToken ct)
    {
        await using var cmd = db.DataSource.CreateCommand("SELECT archived_at IS NOT NULL FROM gc WHERE gc_id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gc });
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    [Fact]
    public async Task Archive_stamps_the_gc_with_its_event_and_unarchive_is_the_only_write_an_archived_gc_takes()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = Guid.NewGuid();
        Assert.True(await new GcCreateService(db.DataSource).CreateAsync(gc, "general", "Plans", _owner, null, ct));

        await Writer().AppendAsync(System(gc, "a1", GcArchiveChange.Archive), ct);
        Assert.True(await IsArchivedAsync(gc, ct));

        await Assert.ThrowsAsync<Bazaar.Server.Gc.GcArchivedException>(() => Writer().AppendAsync(System(gc, "a2", null), ct));
        await Assert.ThrowsAsync<Bazaar.Server.Gc.GcArchivedException>(() => Writer().AppendAsync(System(gc, "a3", GcArchiveChange.Archive), ct));

        // A repeat of the archive key is still answered.
        Assert.True((await Writer().AppendAsync(System(gc, "a1", GcArchiveChange.Archive), ct)).Duplicate);

        await Writer().AppendAsync(System(gc, "u1", GcArchiveChange.Unarchive), ct);
        Assert.False(await IsArchivedAsync(gc, ct));
        await Writer().AppendAsync(System(gc, "after", null), ct);
    }

    [Fact]
    public async Task An_archive_change_on_a_message_event_is_refused()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = Guid.NewGuid();
        Assert.True(await new GcCreateService(db.DataSource).CreateAsync(gc, "general", "Plans", _owner, null, ct));
        var body = await new PlaintextGcBodyCodec().SealAsync(_owner.Id, "hi", ct);
        var request = new AppendRequest(gc, GcEventKinds.Message, AuthorKind.Owner, _owner.Id, SourceTrust.Owner, "m1")
        {
            Message = body,
            Archive = GcArchiveChange.Archive,
        };

        await Assert.ThrowsAsync<ArgumentException>(() => Writer().AppendAsync(request, ct));
    }
}
