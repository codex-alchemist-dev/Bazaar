using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Souls;
using Bazaar.Server.Souls.Postgres;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Tests.Souls;

/// <summary>The privileged backfill seals soul_versions.preferences rows written before souls/0003 (doc 63 section 9, "Sealing what is already written").</summary>
public sealed class SoulVersionsBackfillTests(SoulDb db) : IClassFixture<SoulDb>
{
    private const string _canary = "{\"note\":\"CANARY-soul-backfill-9042\"}";
    private static readonly string _sha = new('a', 64);

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private async Task InsertPlainAsync(Guid soulId, int version, CancellationToken ct)
    {
        await using var cmd = db.DataSource.CreateCommand(
            "INSERT INTO soul_versions (soul_id, version, parent_version, charter_sha256, preferences, content_sha256, author, reason) VALUES ($1, $2, $3, $4, $5, $4, 'owner', 'old')");
        cmd.Parameters.AddWithValue(soulId);
        cmd.Parameters.AddWithValue(version);
        cmd.Parameters.AddWithValue(version == 1 ? DBNull.Value : version - 1);
        cmd.Parameters.AddWithValue(_sha);
        cmd.Parameters.AddWithValue(_canary);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<long> PlainCountAsync(Guid soulId, CancellationToken ct)
    {
        await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM soul_versions WHERE soul_id = $1 AND (preferences IS NOT NULL OR preferences_ct IS NULL)");
        cmd.Parameters.AddWithValue(soulId);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    [Fact]
    public async Task Backfill_seals_old_plain_rows_resumably_and_a_second_run_does_nothing()
    {
        SkipWithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        for (var v = 1; v <= 3; v++)
        {
            await InsertPlainAsync(a, v, ct);
            await InsertPlainAsync(b, v, ct);
        }

        var sealer = SoulDb.NewSealer();
        // Batch size 2 over 6 rows (plus any rows of other tests in the shared table) forces several rounds across both souls.
        Assert.True(await ColumnBackfill.RunAsync(db.DataSource, sealer, SoulVersioningService.BackfillSpec, batchSize: 2, ct) >= 6);
        Assert.Equal(0, await ColumnBackfill.RunAsync(db.DataSource, sealer, SoulVersioningService.BackfillSpec, batchSize: 2, ct));

        Assert.Equal(0L, await PlainCountAsync(a, ct));
        Assert.Equal(0L, await PlainCountAsync(b, ct));
        var service = new SoulVersioningService(db.DataSource, sealer);
        Assert.Equal(_canary, (await service.GetAsync(a, 2, ct))!.PreferencesJson);
        Assert.Equal(3, (await service.ListAsync(b, ct)).Count);
    }

    [Fact]
    public async Task A_sealed_row_opened_with_another_key_fails_closed()
    {
        SkipWithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var soul = Guid.NewGuid();
        await InsertPlainAsync(soul, 1, ct);
        await ColumnBackfill.RunAsync(db.DataSource, SoulDb.NewSealer(), SoulVersioningService.BackfillSpec, batchSize: 10, ct);

        var other = new SoulVersioningService(db.DataSource, SoulDb.NewSealer());
        await Assert.ThrowsAnyAsync<Exception>(() => other.GetAsync(soul, 1, ct));
    }

    [Fact]
    public async Task Plain_and_sealed_rows_in_one_chain_read_correctly()
    {
        SkipWithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var soul = Guid.NewGuid();
        await InsertPlainAsync(soul, 1, ct);
        var sealer = SoulDb.NewSealer();
        var service = new SoulVersioningService(db.DataSource, sealer);
        Assert.Equal(_canary, (await service.GetAsync(soul, 1, ct))!.PreferencesJson);

        await service.AppendAsync(new Bazaar.Contracts.Soul.SoulVersionAppend(soul, 1, _sha, "{\"x\":1}", "owner", "new"), ct);
        var all = await service.ListAsync(soul, ct);
        Assert.Equal(2, all.Count);
        Assert.Equal("{\"x\":1}", all[1].PreferencesJson);
    }
}
