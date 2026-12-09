using System.Security.Cryptography;
using Bazaar.Secrets;
using Bazaar.Secrets.Fakes;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.Generations;
using Bazaar.Server.Identity.Signing;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres.Tests;

/// <summary>
/// The re-wrap of the access-token signing key wraps kept in the secret store (<c>signing-key.*</c> plus <c>identity_signing_key.kek_id</c>) from a
/// retained KEK generation to the active one (doc 14), through the real generations job, real <see cref="AccessTokenSigner"/> and PostgreSQL.
/// </summary>
public sealed class SecretStoreSigningKeyRewrapStoreTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "signing-rewrap-" + Guid.NewGuid().ToString("N"));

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
        RewrapTestSupport.ApplyIdentityMigrationsAsync(dataSource, ct, "0003_signing_key_index");

    private static async Task<PgTestDatabase> CreateDbAsync()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("signrw", MigrateAsync, Ct);
    }

    private static SecretStore NewSecrets() => new(
        new SoftwareKekProvider("test-kek", RandomNumberGenerator.GetBytes(32)),
        new InMemorySecretRecordRepository(),
        new InMemoryAgentRegistry(new FakeTimeProvider(DateTimeOffset.UtcNow)),
        new IdentitySecretPolicy(StaticSecretPolicy.DenyAll),
        new InMemorySecretAuditSink(),
        new FakeTimeProvider(DateTimeOffset.UtcNow));

    private static AccessTokenSigner Signer(NpgsqlDataSource ds, ISecretStore secrets, FileKekProvider kek) =>
        new(new SecretStoreSigningKeyStore(new PostgresSigningKeyIndex(ds), secrets), new TestSigningKeyWrapper(kek), TimeProvider.System);

    private static async Task<Dictionary<Guid, string>> IndexKekIdsAsync(NpgsqlDataSource ds)
    {
        var map = new Dictionary<Guid, string>();
        await using var cmd = ds.CreateCommand("SELECT dek_id, kek_id FROM identity_signing_key");
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            map[reader.GetGuid(0)] = reader.GetString(1);
        }

        return map;
    }

    /// <summary>Key A wrapped under generation 1 (then retired by a rotation), key B under generation 2 (live); generation 3 is active.</summary>
    private async Task<(FileKekProvider Kek, SecretStore Secrets, string TokenA, string TokenB)> SeedAsync(NpgsqlDataSource ds)
    {
        var kek = FileKekProvider.Open(Path.Combine(_root, "keys", "kek.bin"));
        var secrets = NewSecrets();
        var expires = DateTimeOffset.UtcNow.AddHours(1);
        string tokenA;
        string tokenB;
        using (var first = Signer(ds, secrets, kek))
        {
            tokenA = await first.SignAsync(Guid.NewGuid(), Guid.NewGuid(), expires, Ct);
            await RewrapTestSupport.RotateAsync(kek, Ct);
            await first.RotateAsync(Ct);
        }

        using (var second = Signer(ds, secrets, kek))
        {
            tokenB = await second.SignAsync(Guid.NewGuid(), Guid.NewGuid(), expires, Ct);
        }

        await RewrapTestSupport.RotateAsync(kek, Ct);
        return (kek, secrets, tokenA, tokenB);
    }

    [Fact]
    public async Task The_pass_moves_every_wrap_and_index_row_off_each_retained_generation_and_the_signer_verifies_after()
    {
        await using var db = await CreateDbAsync();
        var (kek, secrets, tokenA, tokenB) = await SeedAsync(db.DataSource);
        using var _ = kek;
        var audit = new RecordingAudit();
        using (var before = Signer(db.DataSource, secrets, kek))
        {
            Assert.Null(await before.VerifyAsync(tokenA, Ct)); // under a retained generation the signer refuses (fail closed)
            Assert.Null(await before.VerifyAsync(tokenB, Ct));
        }

        var result = await RewrapTestSupport.Job(kek, [new SecretStoreSigningKeyRewrapStore(db.DataSource, secrets)], [], audit).RewrapAsync(Ct);

        Assert.Equal(KekGenerationJobStatus.Completed, result.Status);
        Assert.Equal(1, result.Generations.Single(g => g.Generation == 1).Rewrapped);
        Assert.Equal(1, result.Generations.Single(g => g.Generation == 2).Rewrapped);
        Assert.All((await IndexKekIdsAsync(db.DataSource)).Values, id => Assert.Equal(kek.KekId, id));
        using var after = Signer(db.DataSource, secrets, kek);
        Assert.NotNull(await after.VerifyAsync(tokenA, Ct)); // the retired key, still inside its grace period
        Assert.NotNull(await after.VerifyAsync(tokenB, Ct));
        Assert.NotNull(await after.SignAsync(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1), Ct));
        Assert.Contains(audit.Records, r => r.Kind == KekRewriter.CompletedAuditKind);
        Assert.Contains(audit.Records, r => r.Kind == "identity.kek.generation.rewrap");
    }

    [Fact]
    public async Task A_row_on_another_retained_generation_is_left_alone_by_a_pass_for_one_generation()
    {
        await using var db = await CreateDbAsync();
        var (kek, secrets, _, _) = await SeedAsync(db.DataSource);
        using var _k = kek;
        var before = await IndexKekIdsAsync(db.DataSource);

        var report = await KekRewriter.RunAsync(kek.GetGeneration(1), kek, [new SecretStoreSigningKeyRewrapStore(db.DataSource, secrets)], new RecordingAudit(), ct: Ct);

        Assert.Equal(1, report.Rewrapped);
        var failed = Assert.Single(report.Failed); // the generation 2 wrap opens under neither generation 1 nor 3
        Assert.Equal(kek.GetGeneration(2).KekId, before[failed]);
        Assert.Equal(kek.GetGeneration(2).KekId, (await IndexKekIdsAsync(db.DataSource))[failed]);
    }

    [Fact]
    public async Task The_pass_resumes_after_a_simulated_crash_even_between_the_index_update_and_the_secret_write()
    {
        await using var db = await CreateDbAsync();
        var (kek, secrets, tokenA, tokenB) = await SeedAsync(db.DataSource);
        using var _ = kek;
        var crashing = new CrashingGuidStore(new SecretStoreSigningKeyRewrapStore(db.DataSource, secrets), crashAfterReplaces: 1);

        var crashed = await RewrapTestSupport.Job(kek, [crashing], [], new RecordingAudit()).RewrapAsync(Ct);
        Assert.Equal(KekGenerationJobStatus.Blocked, crashed.Status);

        // Simulate the worst crash: the index says "active" for a key whose secret still holds the old wrap.
        var ids = await IndexKekIdsAsync(db.DataSource);
        var stale = ids.First(p => p.Value != kek.KekId).Key;
        await using (var cmd = db.DataSource.CreateCommand("UPDATE identity_signing_key SET kek_id = $2 WHERE dek_id = $1"))
        {
            cmd.Parameters.AddWithValue(stale);
            cmd.Parameters.AddWithValue(kek.KekId);
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        crashing.CrashAfterReplaces = null;
        var resumed = await RewrapTestSupport.Job(kek, [crashing], [], new RecordingAudit()).RewrapAsync(Ct);

        Assert.Equal(KekGenerationJobStatus.Completed, resumed.Status);
        Assert.All((await IndexKekIdsAsync(db.DataSource)).Values, id => Assert.Equal(kek.KekId, id));
        using var after = Signer(db.DataSource, secrets, kek);
        Assert.NotNull(await after.VerifyAsync(tokenA, Ct));
        Assert.NotNull(await after.VerifyAsync(tokenB, Ct));

        var again = await RewrapTestSupport.Job(kek, [crashing], [], new RecordingAudit()).RewrapAsync(Ct);
        Assert.Equal(0, again.Generations.Sum(g => g.Rewrapped)); // rows already on the active generation are skipped
    }

    [Fact]
    public async Task Cleared_keys_and_a_missing_secret_store_list_nothing_and_a_changed_wrap_is_a_conflict()
    {
        await using var db = await CreateDbAsync();
        var (kek, secrets, _, _) = await SeedAsync(db.DataSource);
        using var _k = kek;
        var store = new SecretStoreSigningKeyRewrapStore(db.DataSource, secrets);
        Assert.Equal(2, (await store.ListLiveWrapsAsync(null, 10, Ct)).Count);
        Assert.Empty(await new SecretStoreSigningKeyRewrapStore(db.DataSource, null).ListLiveWrapsAsync(null, 10, Ct));

        var row = (await store.ListLiveWrapsAsync(null, 10, Ct))[0];
        Assert.False(await store.ReplaceWrapAsync(row.Id, new byte[] { 1, 2, 3 }, new byte[] { 4 }, "other", Ct));
        Assert.NotEqual("other", (await IndexKekIdsAsync(db.DataSource))[row.Id]);

        // Clear the retired key (its secret is deleted): it is no longer listed, and paging past it still returns the live key.
        await new SecretStoreSigningKeyStore(new PostgresSigningKeyIndex(db.DataSource), secrets).ClearRetiredWrapsAsync(AccessTokenSigner.Scope, DateTimeOffset.UtcNow.AddMinutes(1), Ct);
        var left = await store.ListLiveWrapsAsync(null, 1, Ct);
        Assert.Single(left);
    }
}
