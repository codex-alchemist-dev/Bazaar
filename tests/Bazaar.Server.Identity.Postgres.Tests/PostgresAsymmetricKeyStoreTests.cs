using System.Security.Cryptography;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Identity.Postgres;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Cdax.Identity.Signing;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres.Tests;

/// <summary>The durable store for Identity's asymmetric signing keys (identity/0004), driven through Module.Identity's real service.</summary>
public sealed class PostgresAsymmetricKeyStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        new MigrationRunner(dataSource).MigrateAsync(
            new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly), MigrateCommand.CurrentProvider(), ct);

    private sealed class Audit : ISigningAuditSink
    {
        public Task WriteAsync(SigningAuditRecord record, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Approve : ISigningApprovalGate
    {
        public Task<bool> ApproveAsync(SigningOperation operation, string purpose, int version, string actor, CancellationToken ct) => Task.FromResult(true);
    }

    private static SigningKeyService Service(NpgsqlDataSource ds, byte[] kek) =>
        new([new EcdsaP256Engine()], new AesGcmKeySealer(kek), new PostgresAsymmetricKeyStore(ds), new Audit(), new Approve());

    [Fact]
    public async Task Create_sign_rotate_survives_a_new_service_instance_and_shreds_the_old_private_key()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var db = await PgTestDatabase.CreateAsync("asymkey", MigrateAsync, Ct);
        var kek = RandomNumberGenerator.GetBytes(32);
        var data = new byte[] { 1, 2, 3 };

        string firstFingerprint;
        byte[] oldSignature;
        using (var first = Service(db.DataSource, kek))
        {
            firstFingerprint = (await first.CreateAsync("export", SigningAlgorithm.EcdsaP256Sha256, "test", Ct)).Fingerprint;
            oldSignature = (await first.SignAsync("export", data, "test", Ct)).Signature;
            await first.RotateAsync("export", "test", Ct);
        }

        using var second = Service(db.DataSource, kek);
        var all = await second.ListAsync("export", "test", Ct);
        Assert.Equal([1, 2], all.Select(k => k.Version));
        Assert.Equal(firstFingerprint, all[0].Fingerprint);
        Assert.False(all[0].IsLive);
        Assert.True(await second.VerifyAsync("export", data, oldSignature, 1, Ct));
        Assert.Equal(2, (await second.SignAsync("export", data, "test", Ct)).Version);

        await using var cmd = db.DataSource.CreateCommand("SELECT length(sealed_private_key) FROM identity_asymmetric_key WHERE purpose = 'export' ORDER BY version");
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal(0, reader.GetInt32(0));
        Assert.True(await reader.ReadAsync(Ct));
        Assert.True(reader.GetInt32(0) > 40);
    }

    [Fact]
    public async Task A_second_host_creating_the_same_version_loses_and_a_wrong_kek_cannot_sign()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var db = await PgTestDatabase.CreateAsync("asymkey", MigrateAsync, Ct);
        var kek = RandomNumberGenerator.GetBytes(32);
        using var a = Service(db.DataSource, kek);
        using var b = Service(db.DataSource, kek);
        await a.CreateAsync("status", SigningAlgorithm.EcdsaP256Sha256, "test", Ct);
        var ex = await Assert.ThrowsAsync<SigningKeyException>(() => b.CreateAsync("status", SigningAlgorithm.EcdsaP256Sha256, "test", Ct));
        Assert.Equal(SigningFailure.AlreadyExists, ex.Reason);

        using var wrong = Service(db.DataSource, RandomNumberGenerator.GetBytes(32));
        var ex2 = await Assert.ThrowsAsync<SigningKeyException>(() => wrong.SignAsync("status", new byte[] { 1 }, "test", Ct));
        Assert.Equal(SigningFailure.UnsealFailed, ex2.Reason);
    }
}
