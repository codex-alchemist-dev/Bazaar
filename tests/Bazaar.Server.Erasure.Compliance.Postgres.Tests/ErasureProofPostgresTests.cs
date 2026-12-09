using System.Security.Cryptography;
using Bazaar.Erasure;
using Bazaar.Erasure.Abstractions;
using Bazaar.Erasure.Postgres;
using Bazaar.Server.Compliance;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Db;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Bazaar.Server.Erasure.Compliance.Postgres.Tests;

/// <summary>The erasure proof end to end on a real PostgreSQL: destruction and proof in one transaction, then the compliance counts.</summary>
public sealed class ErasureProofPostgresTests
{
    private const string _skip = "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.";
    private static readonly byte[] _salt = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    private static Task<PgTestDatabase> CreateAsync(CancellationToken ct) => PgTestDatabase.CreateAsync(
        "erasureproof",
        (ds, token) => new MigrationRunner(ds, new BazaarMigrationOptions(16)).MigrateAsync(
            new Ns(new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly)), MigrateCommand.CurrentProvider(), token),
        ct);

    // All common migrations (person_key, audit_log) plus audit/0003 (hash_format and on_behalf_of).
    private sealed class Ns(IMigrationSource inner) : IMigrationSource
    {
        public IReadOnlyList<string> Namespaces() => [BazaarMigrationNamespaces.Common, "audit"];

        public IReadOnlyList<MigrationFile> Load(string ns) => ns == BazaarMigrationNamespaces.Common
            ? inner.Load(ns)
            : ns == "audit" ? [.. inner.Load(ns).Where(f => f.Version == 3)] : [];
    }

    private sealed class HmacSigner(byte[] key, string keyId = "erasure-1") : IErasureProofSigner
    {
        public ValueTask<string> GetLiveKeyIdAsync(CancellationToken ct = default) => ValueTask.FromResult(keyId);

        public ValueTask<byte[]> SignAsync(string signingKeyId, ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
            signingKeyId == keyId ? ValueTask.FromResult(HMACSHA256.HashData(key, data.Span)) : throw new ErasureProofKeyNotLiveException(signingKeyId);

        public ValueTask<bool> VerifyAsync(string signingKeyId, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, CancellationToken ct = default) =>
            ValueTask.FromResult(signingKeyId == keyId && CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, data.Span), signature.Span));
    }

    private sealed class NoHold : ILegalHoldReader
    {
        public Task<bool> IsPersonHeldAsync(Guid personId, CancellationToken ct = default) => Task.FromResult(false);
    }

    private static async Task<Guid> InsertKeyAsync(NpgsqlDataSource ds, Guid person, CancellationToken ct)
    {
        await using var insert = ds.CreateCommand("INSERT INTO person_key (person_id, wrapped_key) VALUES ($1, '\\x0102'::bytea) RETURNING key_id");
        insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = person });
        return (Guid)(await insert.ExecuteScalarAsync(ct))!;
    }

    private static ErasureCoordinator Coordinator(NpgsqlDataSource ds, IErasureProofSigner signer, ITransactionalAuditLog audit, TimeProvider clock)
    {
        var settings = new ConfiguredErasureProofSettings(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Erasure:Proof:SubjectSalt"] = Convert.ToBase64String(_salt),
            ["Bazaar:Erasure:BackupWindowDays"] = "35",
        }).Build());
        return new ErasureCoordinator(new PostgresPersonKeyEraser(ds), new NoHold(), [], null, signer, settings, settings, audit, clock);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task A_completed_erasure_stores_a_proof_row_and_the_source_counts_and_verifies_it()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await CreateAsync(ct);
        var person = Guid.NewGuid();
        var keyId = await InsertKeyAsync(db.DataSource, person, ct);
        var signer = new HmacSigner(RandomNumberGenerator.GetBytes(32));
        var t = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

        var report = await Coordinator(db.DataSource, signer, new PostgresAuditLog(db.DataSource), new FixedClock(t)).EraseAsync(person, ct);

        Assert.True(report.ProofIssued);
        await using var read = db.DataSource.CreateCommand("SELECT kind, payload::text FROM audit_log WHERE kind = 'erasure.proof'");
        await using var reader = await read.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        var payload = reader.GetString(1);
        Assert.False(await reader.ReadAsync(ct));
        Assert.DoesNotContain(person.ToString("D"), payload, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(keyId.ToString("D"), payload, StringComparison.Ordinal);
        await reader.CloseAsync();

        var source = new PostgresErasureProofSource(db.DataSource, signer);
        Assert.Equal(new ErasureProofSummary(1, 1), await source.SummariseAsync(t, t.AddMinutes(1), ct));
        // [from, until): the row at t is in a range starting at t and out of one ending at t.
        Assert.Equal(new ErasureProofSummary(0, 0), await source.SummariseAsync(t.AddMinutes(-5), t, ct));
        Assert.Equal(new ErasureProofSummary(0, 0), await source.SummariseAsync(t.AddMinutes(1), t.AddMinutes(2), ct));
        // A different key or no signer verifies nothing.
        Assert.Equal(new ErasureProofSummary(1, 0), await new PostgresErasureProofSource(db.DataSource, new HmacSigner(RandomNumberGenerator.GetBytes(32))).SummariseAsync(t, t.AddMinutes(1), ct));
        Assert.Equal(new ErasureProofSummary(1, 0), await new PostgresErasureProofSource(db.DataSource).SummariseAsync(t, t.AddMinutes(1), ct));
    }

    [Fact]
    public async Task A_tampered_row_is_counted_but_not_verified()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await CreateAsync(ct);
        var signer = new HmacSigner(RandomNumberGenerator.GetBytes(32));
        var t = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var audit = new PostgresAuditLog(db.DataSource);
        var person = Guid.NewGuid();
        await InsertKeyAsync(db.DataSource, person, ct);
        await Coordinator(db.DataSource, signer, audit, new FixedClock(t)).EraseAsync(person, ct);

        // A forged row: a valid-looking document whose signature was made by another key, and one that is not a proof at all.
        var forged = ErasureProofDocument.Write(
            ErasureProof.Create(new byte[32], ["k"], ["s"], t.AddDays(1), t, "erasure-1"), new byte[32]);
        await audit.AppendAsync(new AuditEntry(t.AddSeconds(1), "system:test", ErasureProofDocument.Kind, forged), ct);
        await audit.AppendAsync(new AuditEntry(t.AddSeconds(2), "system:test", ErasureProofDocument.Kind, """{"junk":true}"""), ct);

        Assert.Equal(new ErasureProofSummary(3, 1), await new PostgresErasureProofSource(db.DataSource, signer).SummariseAsync(t, t.AddMinutes(1), ct));
    }

    [Fact]
    public async Task A_failing_proof_append_rolls_the_key_destruction_back()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await CreateAsync(ct);
        var person = Guid.NewGuid();
        await InsertKeyAsync(db.DataSource, person, ct);
        var t = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

        var report = await Coordinator(db.DataSource, new HmacSigner(RandomNumberGenerator.GetBytes(32)), new FailingAudit(), new FixedClock(t)).EraseAsync(person, ct);

        Assert.Equal(PersonKeyOutcome.Failed, report.KeyOutcome);
        await using var check = db.DataSource.CreateCommand("SELECT destroyed_at IS NULL FROM person_key WHERE person_id = $1");
        check.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = person });
        Assert.True((bool)(await check.ExecuteScalarAsync(ct))!);
    }

    private sealed class FailingAudit : ITransactionalAuditLog
    {
        public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => throw new InvalidOperationException("down");

        public Task AppendInTransactionAsync(System.Data.Common.DbConnection conn, System.Data.Common.DbTransaction tx, AuditEntry e, CancellationToken ct = default) =>
            throw new InvalidOperationException("down");
    }

    [Fact]
    public async Task A_reversed_range_is_refused_and_the_component_registers_the_source()
    {
        var source = new PostgresErasureProofSource(new NpgsqlDataSourceBuilder("Host=127.0.0.1;Port=1").Build());
        var t = DateTimeOffset.UtcNow;
        await Assert.ThrowsAsync<ArgumentException>(() => source.SummariseAsync(t.AddDays(1), t, TestContext.Current.CancellationToken));

        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new ErasureProofComplianceComponent().AddServices(services, new ConfigurationBuilder().Build());
        Assert.Contains(services, d => d.ServiceType == typeof(IErasureProofSource));
    }
}
