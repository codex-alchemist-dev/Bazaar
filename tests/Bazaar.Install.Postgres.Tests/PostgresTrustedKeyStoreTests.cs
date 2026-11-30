using System.Security.Cryptography;
using Bazaar.Install.Trust;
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

        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", p384, _now.AddYears(-1), _now.AddYears(1)), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Add_refuses_an_id_that_is_not_printable_ascii()
    {
        using var source = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var store = new PostgresTrustedKeyStore(source);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(new TrustedModuleKey("key 1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(new TrustedModuleKey("key-1", "", key, _now.AddYears(-1), _now.AddYears(1)), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Add_refuses_an_inverted_validity_window()
    {
        using var source = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var store = new PostgresTrustedKeyStore(source);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now, _now), TestContext.Current.CancellationToken));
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
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)) { ModuleIdScopes = ["bazaar"] }, ct);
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
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now));

        Assert.Null(store.Find("no-such-key"));
    }

    [Fact]
    public async Task Duplicate_ids_are_refused()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var trusted = new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1));
        await store.AddAsync(trusted, ct);

        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(trusted, ct));
    }

    [Fact]
    public async Task Revoke_reports_the_key_and_find_shows_it_revoked()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), ct);
        Assert.NotNull(store.Find("key-1"));

        Assert.True(await store.RevokeAsync("key-1", ct));
        Assert.False(await store.RevokeAsync("key-1", ct));
        Assert.False(await store.RevokeAsync("no-such-key", ct));
        Assert.True(store.Find("key-1")!.Revoked);
    }

    [Fact]
    public async Task A_revocation_made_elsewhere_takes_effect_once_the_cache_ttl_passes()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await TrustedKeyDb.CreateAsync(ct);
        var time = new FakeTimeProvider(_now);
        var store = new PostgresTrustedKeyStore(db.DataSource, time, TimeSpan.FromSeconds(30));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)), ct);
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
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await store.AddAsync(new TrustedModuleKey("key-1", "publisher-1", key, _now.AddYears(-1), _now.AddYears(1)) { ModuleIdScopes = ["bazaar", "acme.tools"] }, ct);

        var found = store.Find("key-1");

        Assert.NotNull(found);
        Assert.Equal<string>(["bazaar", "acme.tools"], found.ModuleIdScopes);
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
        var store = new PostgresTrustedKeyStore(db.DataSource, new FakeTimeProvider(_now));

        Assert.Null(store.Find("key-384"));
    }
}

/// <summary>A migrated test database holding this module's one file. Nothing else is needed: the table has no foreign keys.</summary>
internal static class TrustedKeyDb
{
    private const string ResourceName = "Bazaar.Install.Postgres.Sql.components.install_postgres.0001_module_trusted_key.sql";

    public static Task<PgTestDatabase> CreateAsync(CancellationToken ct) => PgTestDatabase.CreateAsync("trust", MigrateAsync, ct);

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct)
    {
        using var stream = typeof(PostgresTrustedKeyStore).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"{ResourceName} is not embedded.");
        using var reader = new StreamReader(stream);
        await using var cmd = dataSource.CreateCommand(await reader.ReadToEndAsync(ct));
        await cmd.ExecuteNonQueryAsync(ct);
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
