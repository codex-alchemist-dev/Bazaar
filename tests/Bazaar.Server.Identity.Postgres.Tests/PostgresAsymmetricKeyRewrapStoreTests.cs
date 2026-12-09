using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.Generations;
using Bazaar.Server.Identity.Signing;
using Bazaar.Testing.Postgres;
using Cdax.Identity.Signing;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres.Tests;

/// <summary>
/// The re-wrap of <c>identity_asymmetric_key.sealed_private_key</c> (sealed by <see cref="KekKeySealer"/>) from a retained KEK generation to the
/// active one (doc 14), through the real generations job and Module.Identity's real <see cref="SigningKeyService"/> (which pins the associated data).
/// </summary>
public sealed class PostgresAsymmetricKeyRewrapStoreTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "asym-rewrap-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is harmless.
        }
    }

    private static Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        RewrapTestSupport.ApplyIdentityMigrationsAsync(dataSource, ct, "0004_asymmetric_signing_key");

    private static async Task<PgTestDatabase> CreateDbAsync()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("asymrw", MigrateAsync, Ct);
    }

    private sealed class Audit : ISigningAuditSink
    {
        public Task WriteAsync(SigningAuditRecord record, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Approve : ISigningApprovalGate
    {
        public Task<bool> ApproveAsync(SigningOperation operation, string purpose, int version, string actor, CancellationToken ct) => Task.FromResult(true);
    }

    private static SigningKeyService Service(NpgsqlDataSource ds, FileKekProvider kek) =>
        new([new EcdsaP256Engine()], new KekKeySealer(kek), new PostgresAsymmetricKeyStore(ds), new Audit(), new Approve());

    private static async Task<Dictionary<string, string>> SealedKekIdsAsync(NpgsqlDataSource ds)
    {
        var map = new Dictionary<string, string>();
        await using var cmd = ds.CreateCommand("SELECT purpose, version, sealed_private_key FROM identity_asymmetric_key WHERE length(sealed_private_key) > 0");
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            Assert.True(KekSealedValue.TryParse(reader.GetFieldValue<byte[]>(2), out var kekId, out _));
            map[reader.GetString(0) + ":" + reader.GetInt32(1)] = kekId;
        }

        return map;
    }

    private static readonly byte[] _data = [9, 8, 7];

    /// <summary>"export" v1 sealed under generation 1 (retired by a rotation), "export" v2 and "status" v1 sealed under generation 2; generation 3 is active.</summary>
    private async Task<(FileKekProvider Kek, byte[] OldSignature)> SeedAsync(NpgsqlDataSource ds)
    {
        var kek = FileKekProvider.Open(Path.Combine(_root, "keys", "kek.bin"));
        byte[] oldSignature;
        using (var first = Service(ds, kek))
        {
            await first.CreateAsync("export", SigningAlgorithm.EcdsaP256Sha256, "test", Ct);
            oldSignature = (await first.SignAsync("export", _data, "test", Ct)).Signature;
        }

        await RewrapTestSupport.RotateAsync(kek, Ct);
        using (var second = Service(ds, kek))
        {
            await second.RotateAsync("export", "test", Ct);
            await second.CreateAsync("status", SigningAlgorithm.EcdsaP256Sha256, "test", Ct);
        }

        await RewrapTestSupport.RotateAsync(kek, Ct);
        return (kek, oldSignature);
    }

    [Fact]
    public async Task The_pass_moves_every_live_sealed_key_and_the_real_signing_service_still_signs_and_verifies()
    {
        await using var db = await CreateDbAsync();
        var (kek, oldSignature) = await SeedAsync(db.DataSource);
        using var _ = kek;
        var audit = new RecordingAudit();
        var before = await SealedKekIdsAsync(db.DataSource);
        Assert.Equal(2, before.Values.Count(id => id == kek.GetGeneration(2).KekId));
        Assert.DoesNotContain(kek.KekId, before.Values);

        var result = await RewrapTestSupport.Job(kek, [], [new PostgresAsymmetricKeyRewrapStore(db.DataSource)], audit).RewrapAsync(Ct);

        Assert.Equal(KekGenerationJobStatus.Completed, result.Status);
        Assert.Equal(0, result.Generations.Single(g => g.Generation == 1).Rewrapped); // v1 export is retired (shredded): nothing sealed under generation 1 is left
        Assert.Equal(2, result.Generations.Single(g => g.Generation == 2).Rewrapped);
        var after = await SealedKekIdsAsync(db.DataSource);
        Assert.Equal(2, after.Count);
        Assert.All(after.Values, id => Assert.Equal(kek.KekId, id));
        using var service = Service(db.DataSource, kek);
        var fresh = await service.SignAsync("export", _data, "test", Ct);
        Assert.Equal(2, fresh.Version);
        Assert.True(await service.VerifyAsync("export", _data, fresh.Signature, 2, Ct));
        Assert.True(await service.VerifyAsync("export", _data, oldSignature, 1, Ct)); // the retired key keeps its public half
        Assert.True((await service.SignAsync("status", _data, "test", Ct)).Signature.Length > 0);
        Assert.Contains(audit.Records, r => r.Kind == KekRewriter.CompletedAuditKind);
    }

    [Fact]
    public async Task A_row_on_another_generation_is_left_alone_and_a_crash_resumes_without_touching_moved_rows()
    {
        await using var db = await CreateDbAsync();
        var (kek, _) = await SeedAsync(db.DataSource);
        using var _k = kek;
        var real = new PostgresAsymmetricKeyRewrapStore(db.DataSource);

        // A pass for generation 1 finds no live row under it: the generation 2 rows fail to open and stay as they are.
        var report = await KekRewriter.RunAsync(kek.GetGeneration(1), kek, [], [real], new RecordingAudit(), ct: Ct);
        Assert.Equal(0, report.Rewrapped);
        Assert.Equal(2, report.FailedKeys.Count);
        Assert.Equal(2, (await SealedKekIdsAsync(db.DataSource)).Values.Count(id => id == kek.GetGeneration(2).KekId));

        var crashing = new CrashingKeyedStore(real, crashAfterReplaces: 1);
        var crashed = await RewrapTestSupport.Job(kek, [], [crashing], new RecordingAudit()).RewrapAsync(Ct);
        Assert.Equal(KekGenerationJobStatus.Blocked, crashed.Status);
        Assert.Equal(1, (await SealedKekIdsAsync(db.DataSource)).Values.Count(id => id == kek.KekId));

        crashing.CrashAfterReplaces = null;
        var resumed = await RewrapTestSupport.Job(kek, [], [crashing], new RecordingAudit()).RewrapAsync(Ct);

        Assert.Equal(KekGenerationJobStatus.Completed, resumed.Status);
        Assert.Equal(1, resumed.Generations.Single(g => g.Generation == 2).Rewrapped); // the row moved before the crash is skipped
        Assert.All((await SealedKekIdsAsync(db.DataSource)).Values, id => Assert.Equal(kek.KekId, id));
        using var service = Service(db.DataSource, kek);
        Assert.True((await service.SignAsync("export", _data, "test", Ct)).Signature.Length > 0);
        Assert.True((await service.SignAsync("status", _data, "test", Ct)).Signature.Length > 0);
    }

    [Fact]
    public async Task A_changed_wrap_is_a_conflict_and_the_key_format_is_the_sealers()
    {
        await using var db = await CreateDbAsync();
        var (kek, _) = await SeedAsync(db.DataSource);
        using var _k = kek;
        var store = new PostgresAsymmetricKeyRewrapStore(db.DataSource);
        var rows = await store.ListLiveWrapsAsync(null, 10, Ct);
        Assert.Equal(["export:0000000002", "status:0000000001"], rows.Select(r => r.Key));
        Assert.All(rows, r => Assert.Equal(kek.GetGeneration(2).KekId, r.KekId));

        Assert.False(await store.ReplaceWrapAsync(rows[0].Key, new byte[] { 1, 2, 3 }, new byte[] { 4 }, "other", Ct));
        Assert.Equal(rows.Select(r => r.KekId), (await store.ListLiveWrapsAsync(null, 10, Ct)).Select(r => r.KekId));

        var page = await store.ListLiveWrapsAsync(rows[0].Key, 10, Ct);
        Assert.Equal(["status:0000000001"], page.Select(r => r.Key));
    }
}
