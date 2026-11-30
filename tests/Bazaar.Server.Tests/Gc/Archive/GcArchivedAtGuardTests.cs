using System.Reflection;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Write;
using Npgsql;

namespace Bazaar.Server.Tests.Gc.Archive;

/// <summary>
/// [PROPOSED] doc 01, "Attachments, embeds, archiving": <c>archived_at</c> is cleared only by the unarchive path. Migration gc/0009 adds a
/// BEFORE UPDATE trigger that refuses a clear unless <c>bazaar.allow_unarchive</c> is on for the transaction, and the log writer turns the
/// flag on for the one unarchive UPDATE only. This class needs Docker.
/// </summary>
public sealed class GcArchivedAtGuardTests(GcDb db) : IClassFixture<GcDb>
{
    private static readonly GcPrincipal _owner = new(Guid.Parse("aaaaaaaa-aaaa-7aaa-8aaa-aaaaaaaaaaaa"), PrincipalKind.Owner, "Owner");

    [Fact]
    public async Task A_plain_update_cannot_clear_or_change_archived_at_but_the_unarchive_path_still_works()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = Guid.NewGuid();
        Assert.True(await new GcCreateService(db.DataSource).CreateAsync(gc, "general", "Plans", _owner, null, ct));
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        AppendRequest Change(string key, GcArchiveChange c) =>
            new(gc, GcEventKinds.System, AuthorKind.Owner, _owner.Id, SourceTrust.Owner, key) { PayloadJson = "{\"action\":\"x\"}", Archive = c };

        await writer.AppendAsync(Change("a1", GcArchiveChange.Archive), ct);

        async Task RunAsync(string sql)
        {
            await using var cmd = db.DataSource.CreateCommand(sql);
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gc });
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await Assert.ThrowsAsync<PostgresException>(() => RunAsync("UPDATE gc SET archived_at = NULL WHERE gc_id = $1"));
        await Assert.ThrowsAsync<PostgresException>(() => RunAsync("UPDATE gc SET archived_at = now() + interval '1 day' WHERE gc_id = $1"));
        Assert.True(await db.ScalarAsync<bool>("SELECT archived_at IS NOT NULL FROM gc WHERE gc_id = $1", gc));

        await writer.AppendAsync(Change("u1", GcArchiveChange.Unarchive), ct);
        Assert.False(await db.ScalarAsync<bool>("SELECT archived_at IS NOT NULL FROM gc WHERE gc_id = $1", gc));
    }
}

/// <summary>[PROPOSED] SQL-shape checks for the archived_at guard (gc/0009) and the writer flag. No database needed.</summary>
public sealed class GcArchivedAtGuardShapeTests
{
    private static string Const(string name) =>
        (string)typeof(GcLogWriter).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;

    private static string MigrationText()
    {
        var assembly = typeof(Bazaar.Server.Sql.SqlAssembly).Assembly;
        var name = assembly.GetManifestResourceNames().Single(n => n.Contains("0009_archived_at_guard", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    [Fact]
    public void The_migration_is_embedded_idempotent_and_fails_closed()
    {
        var sql = MigrationText();
        Assert.Contains("CREATE OR REPLACE FUNCTION gc_archived_at_guard", sql, StringComparison.Ordinal);
        Assert.Contains("DROP TRIGGER IF EXISTS gc_archived_at_guard ON gc", sql, StringComparison.Ordinal);
        Assert.Contains("BEFORE UPDATE OF archived_at ON gc", sql, StringComparison.Ordinal);
        // A missing setting reads as off; only the exact value 'on' lets a clear through.
        Assert.Contains("COALESCE(current_setting('bazaar.allow_unarchive', true), 'off') IS DISTINCT FROM 'on'", sql, StringComparison.Ordinal);
        Assert.Contains("one value to another", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void The_writer_turns_the_flag_on_for_the_unarchive_update_only_and_local_to_the_transaction()
    {
        Assert.Equal("SELECT set_config('bazaar.allow_unarchive', 'on', true)", Const("_allowunarchivesql"));
        Assert.Equal("SELECT set_config('bazaar.allow_unarchive', 'off', true)", Const("_disallowunarchivesql"));
        Assert.DoesNotContain("allow_unarchive", Const("_archivesql"), StringComparison.Ordinal);
        Assert.DoesNotContain("allow_unarchive", Const("_unarchivesql"), StringComparison.Ordinal);
    }
}
