using System.Data.Common;
using System.Security.Cryptography;
using Bazaar.Install.Trust;
using Bazaar.Server.Security.Audit;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Bazaar.Install.Postgres.Tests;

/// <summary>Refusals that happen before any database call. The data source is built but never opened.</summary>
public sealed class PostgresTrustedKeyStoreValidationTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Add_refuses_a_key_that_is_not_p256()
    {
        using var source = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var store = new PostgresTrustedKeyStore(source);
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);

        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", p384, _now.AddYears(-1), _now.AddYears(1)), "owner", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Add_refuses_an_id_that_is_not_printable_ascii()
    {
        using var source = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var store = new PostgresTrustedKeyStore(source);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(new TrustedModuleKey("key 1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), "owner", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(new TrustedModuleKey("key-1", "", key, _now.AddYears(-1), _now.AddYears(1)), "owner", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Add_refuses_an_inverted_validity_window()
    {
        using var source = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var store = new PostgresTrustedKeyStore(source);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now, _now), "owner", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Find_rejects_a_null_id()
    {
        using var source = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var store = new PostgresTrustedKeyStore(source);

        Assert.Throws<ArgumentNullException>(() => store.Find(null!));
    }
}

/// <summary>Database behaviour of the store. Runs only when <c>BAZAAR_TEST_PG</c> names a PostgreSQL, like the other Postgres tests.</summary>
public sealed class PostgresTrustedKeyStoreTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Find_after_add_returns_the_same_fields()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now), audit: new RecordingAudit());
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)) { ModuleIdScopes = ["bazaar"] }, "owner", ct);
        var found = store.Find("key-1");

        Assert.NotNull(found);
        Assert.Equal("key-1", found.KeyId);
        Assert.Equal("publisher-1", found.PublisherId);
        Assert.Equal(_now.AddYears(-1), found.NotBefore);
        Assert.Equal(_now.AddYears(1), found.NotAfter);
        Assert.False(found.Revoked);
        Assert.Equal<byte[]>(key.ExportSubjectPublicKeyInfo(), found.PublicKey.ExportSubjectPublicKeyInfo());
    }

    [Fact]
    public async Task Find_returns_null_for_an_unknown_id()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now), audit: new RecordingAudit());

        Assert.Null(store.Find("no-such-key"));
    }

    [Fact]
    public async Task Duplicate_ids_are_refused()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now), audit: new RecordingAudit());
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var trusted = new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1));
        await store.AddAsync(trusted, "owner", ct);

        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(trusted, "owner", ct));
    }

    [Fact]
    public async Task Revoke_reports_the_key_and_find_shows_it_revoked()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now), audit: new RecordingAudit());
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), "owner", ct);
        Assert.NotNull(store.Find("key-1"));

        Assert.True(await store.RevokeAsync("key-1", "owner", ct));
        Assert.False(await store.RevokeAsync("key-1", "owner", ct));
        Assert.False(await store.RevokeAsync("no-such-key", "owner", ct));
        Assert.True(store.Find("key-1")!.Revoked);
    }

    [Fact]
    public async Task A_new_store_over_the_same_database_still_trusts_the_key_and_the_revocation_after_a_restart()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var before = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now), audit: new RecordingAudit());
        await before.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), "owner", ct);
        await before.AddAsync(new TrustedModuleKey("key-2", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), "owner", ct);
        Assert.True(await before.RevokeAsync("key-2", "owner", ct));

        // A restart builds a new store with an empty cache: only the database remembers.
        var after = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now), audit: new RecordingAudit());

        Assert.False(after.Find("key-1")!.Revoked);
        Assert.True(after.Find("key-2")!.Revoked);
        Assert.Null(after.Find("never-added"));
    }

    [Fact]
    public void A_database_that_cannot_be_reached_reads_as_an_unknown_key()
    {
        using var source = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=unused;Timeout=1;Command Timeout=1");
        var store = new PostgresTrustedKeyStore(source);

        Assert.Null(store.Find("key-1"));
    }

    [Fact]
    public async Task A_revocation_made_elsewhere_takes_effect_once_the_cache_ttl_passes()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var time = new FakeTimeProvider(_now);
        var store = new PostgresTrustedKeyStore(db.DataSource, time, TimeSpan.FromSeconds(30), new RecordingAudit());
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), "owner", ct);
        Assert.False(store.Find("key-1")!.Revoked);

        // A revocation written around the store (another process) is not seen while the entry is cached.
        await TrustedKeyDb.ExecAsync(db.DataSource, "UPDATE module_trusted_key SET revoked_at = now() WHERE key_id = $1", ct, "key-1");
        Assert.False(store.Find("key-1")!.Revoked);

        time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(store.Find("key-1")!.Revoked);
    }

    [Fact]
    public async Task Scopes_round_trip()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now), audit: new RecordingAudit());
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)) { ModuleIdScopes = ["bazaar", "acme.tools"] }, "owner", ct);

        var found = store.Find("key-1");

        Assert.NotNull(found);
        Assert.Equal<string>(["bazaar", "acme.tools"], found.ModuleIdScopes);
    }

    [Fact]
    public async Task Ids_of_exactly_256_characters_are_stored_and_the_database_refuses_257_and_spaces()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now), audit: new RecordingAudit());
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var longest = new string('k', 256);

        await store.AddAsync(new TrustedModuleKey(longest, "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), "owner", ct);
        Assert.NotNull(store.Find(longest));

        // The store refuses these before the database sees them, so check the table's own constraints directly.
        await Assert.ThrowsAsync<PostgresException>(() => TrustedKeyDb.ExecAsync(db.DataSource,
            "INSERT INTO module_trusted_key (key_id, publisher_id, public_key_spki, not_before, not_after) VALUES ($1, 'p', '\\x01', now(), now() + interval '1 day')", ct, new string('k', 257)));
        await Assert.ThrowsAsync<PostgresException>(() => TrustedKeyDb.ExecAsync(db.DataSource,
            "INSERT INTO module_trusted_key (key_id, publisher_id, public_key_spki, not_before, not_after) VALUES ('has space', 'p', '\\x01', now(), now() + interval '1 day')", ct));
    }

    [Fact]
    public async Task A_stored_key_that_is_not_p256_is_unknown()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        await TrustedKeyDb.ExecAsync(
            db.DataSource,
            "INSERT INTO module_trusted_key (key_id, publisher_id, public_key_spki, not_before, not_after) VALUES ($1, $2, $3, $4, $5)",
            ct,
            "key-384", "publisher-1", p384.ExportSubjectPublicKeyInfo(), _now.AddYears(-1), _now.AddYears(1));
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now), audit: new RecordingAudit());

        Assert.Null(store.Find("key-384"));
    }
}

/// <summary>A test database migrated with this module's embedded files in order. Nothing else is needed: the table has no foreign keys.</summary>
internal static class TrustedKeyDb
{
    private const string _resourcePrefix = "Bazaar.Install.Postgres.Sql.components.install_postgres.";

    public static Task<PgTestDatabase> CreateAsync(CancellationToken ct) => PgTestDatabase.CreateAsync("trust", MigrateAsync, ct);

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct)
    {
        var assembly = typeof(PostgresTrustedKeyStore).Assembly;
        var names = assembly.GetManifestResourceNames().Where(n => n.StartsWith(_resourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(names.Length >= 2, "The trust store migrations are not embedded.");
        foreach (var name in names)
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            await using var cmd = dataSource.CreateCommand(await reader.ReadToEndAsync(ct));
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public static async Task ExecAsync(NpgsqlDataSource dataSource, string sql, CancellationToken ct, params object[] args)
    {
        await using var cmd = dataSource.CreateCommand(sql);
        foreach (var arg in args)
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = arg });
        }

        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>Collects audit entries appended through the store's transaction, and can be told to fail so atomicity can be checked.</summary>
internal sealed class RecordingAudit : ITransactionalAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Fail { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        Entries.Add(e);
        return Task.CompletedTask;
    }

    public Task AppendInTransactionAsync(DbConnection conn, DbTransaction tx, AuditEntry e, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tx);
        if (Fail)
        {
            throw new InvalidOperationException("audit refused");
        }

        Entries.Add(e);
        return Task.CompletedTask;
    }
}

public sealed class PostgresTrustedKeyStoreAuditTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Add_and_revoke_write_one_audit_entry_each_with_the_actor_and_no_key_material()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var audit = new RecordingAudit();
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now), audit: audit);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)) { ModuleIdScopes = ["bazaar"] }, "owner:dom", ct);
        Assert.True(await store.RevokeAsync("key-1", "owner:dom", ct));
        Assert.False(await store.RevokeAsync("key-1", "owner:dom", ct));

        Assert.Equal(["module_trust.key_added", "module_trust.key_revoked"], audit.Entries.Select(e => e.Kind));
        Assert.All(audit.Entries, e => Assert.Equal("owner:dom", e.Actor));
        Assert.Contains("\"key_id\":\"key-1\"", audit.Entries[0].Payload);
        Assert.Contains("bazaar", audit.Entries[0].Payload);
        Assert.DoesNotContain(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), audit.Entries[0].Payload);
    }

    [Fact]
    public async Task A_failing_audit_rolls_the_add_and_the_revoke_back()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var audit = new RecordingAudit();
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now), TimeSpan.FromMilliseconds(1), audit);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        audit.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), "owner", ct));
        Assert.Null(store.Find("key-1"));

        audit.Fail = false;
        await store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), "owner", ct);
        audit.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RevokeAsync("key-1", "owner", ct));
        Assert.False(store.Find("key-1")!.Revoked);
    }

    [Fact]
    public async Task With_no_audit_log_add_and_revoke_refuse_and_lookups_still_work()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), "owner", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RevokeAsync("key-1", "owner", ct));
        Assert.Null(store.Find("key-1"));
    }
}
