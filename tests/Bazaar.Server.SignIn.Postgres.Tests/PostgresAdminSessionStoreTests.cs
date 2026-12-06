using System.Security.Cryptography;
using System.Text;
using Bazaar.Roles.Abstractions;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.WebAdmin;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.SignIn.Postgres.Tests;

/// <summary>The migration as embedded in the assembly (no database needed).</summary>
public class AdminSessionMigrationTests
{
    [Fact]
    public void Signin_namespace_holds_migration_0002_admin_session()
    {
        var file = Assert.Single(new EmbeddedMigrationSource(typeof(PostgresAdminSessionStore).Assembly).Load("signin"), f => f.Version == 2);
        Assert.Equal("admin_session", file.Name);
        Assert.Contains("CREATE TABLE admin_session (", file.Sql);
    }
}

/// <summary>
/// The durable panel session store against PostgreSQL (<c>BAZAAR_TEST_PG</c>, or Testcontainers). Each test gets its own database; a
/// "restart" is a second store over a second data source on the same database.
/// </summary>
public class PostgresAdminSessionStoreTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly AdminIdentity _who = new(Guid.NewGuid(), PrincipalKind.Human, Guid.NewGuid());

    private sealed class FakeRevocation : IAdminRevocationCheck
    {
        public HashSet<Guid> RevokedDevices { get; } = [];

        public Task<bool> IsRevokedAsync(Guid principalId, Guid deviceId, CancellationToken ct = default) =>
            Task.FromResult(RevokedDevices.Contains(deviceId));
    }

    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("adminsessions", MigrateAsync, ct);
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        await new MigrationRunner(dataSource).MigrateAsync(
            new EmbeddedMigrationSource(typeof(PostgresAdminSessionStore).Assembly), MigrateCommand.CurrentProvider(), ct);

    private static PostgresAdminSessionStore Store(NpgsqlDataSource ds, IAdminRevocationCheck? revocation = null, AdminSessionOptions? options = null) =>
        new(ds, options ?? AdminSessionOptions.Default, revocation ?? new FakeRevocation());

    [Fact]
    public async Task Session_survives_a_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var created = await Store(db.DataSource).CreateAsync(_who, _t0, ct);

        // The restart: a new store over a new data source, nothing in memory.
        await using var other = NpgsqlDataSource.Create(db.DataSource.ConnectionString);
        var session = await Store(other).ValidateAsync(created.CookieValue, _t0.AddMinutes(1), ct);

        Assert.NotNull(session);
        Assert.Equal(_who.PrincipalId, session.PrincipalId);
        Assert.Equal(PrincipalKind.Human, session.Kind);
        Assert.Equal(_who.DeviceId, session.DeviceId);
        Assert.Equal(created.Session.Id, session.Id);
        Assert.Equal(_t0 + AdminSessionOptions.MaxAbsolute, session.AbsoluteExpiry);
    }

    [Fact]
    public async Task Only_the_hash_is_stored()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var created = await Store(db.DataSource).CreateAsync(_who, _t0, ct);

        await using var cmd = db.DataSource.CreateCommand("SELECT id FROM admin_session");
        var stored = (string)(await cmd.ExecuteScalarAsync(ct))!;

        Assert.NotEqual(created.CookieValue, stored);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(created.CookieValue))), stored);
        Assert.Equal(stored, created.Session.Id);
        // The id is not accepted as a cookie, and junk is refused.
        var store = Store(db.DataSource);
        Assert.Null(await store.ValidateAsync(stored, _t0, ct));
        Assert.Null(await store.ValidateAsync("", _t0, ct));
        Assert.Null(await store.ValidateAsync(new string('a', 5000), _t0, ct));
    }

    [Fact]
    public async Task Sliding_expiry_extends_with_activity_then_lapses()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = Store(db.DataSource);
        var c = await store.CreateAsync(_who, _t0, ct);

        var s1 = await store.ValidateAsync(c.CookieValue, _t0.AddMinutes(10), ct);
        Assert.NotNull(s1);
        Assert.Equal(_t0.AddMinutes(10), s1.LastSeen);
        Assert.NotNull(await store.ValidateAsync(c.CookieValue, _t0.AddMinutes(24), ct));
        Assert.Null(await store.ValidateAsync(c.CookieValue, _t0.AddMinutes(39), ct));
        Assert.Null(await store.ValidateAsync(c.CookieValue, _t0.AddMinutes(39), ct));
    }

    [Fact]
    public async Task Absolute_expiry_ends_the_session_despite_activity()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = Store(db.DataSource);
        var c = await store.CreateAsync(_who, _t0, ct);

        var now = _t0;
        while (now + TimeSpan.FromMinutes(10) < _t0 + AdminSessionOptions.MaxAbsolute)
        {
            now += TimeSpan.FromMinutes(10);
            Assert.NotNull(await store.ValidateAsync(c.CookieValue, now, ct));
        }

        Assert.Null(await store.ValidateAsync(c.CookieValue, _t0 + AdminSessionOptions.MaxAbsolute, ct));
    }

    [Fact]
    public async Task Loose_options_are_clamped_and_tighter_ones_honoured()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var loose = Store(db.DataSource, options: new AdminSessionOptions(TimeSpan.FromDays(1), TimeSpan.FromDays(30)));
        var c = await loose.CreateAsync(_who, _t0, ct);
        Assert.Equal(_t0 + AdminSessionOptions.MaxAbsolute, c.Session.AbsoluteExpiry);
        Assert.Null(await loose.ValidateAsync(c.CookieValue, _t0 + AdminSessionOptions.MaxSliding + TimeSpan.FromSeconds(1), ct));

        var tight = Store(db.DataSource, options: new AdminSessionOptions(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)));
        var t = await tight.CreateAsync(_who, _t0, ct);
        Assert.Equal(_t0.AddMinutes(5), t.Session.AbsoluteExpiry);
        Assert.Null(await tight.ValidateAsync(t.CookieValue, _t0.AddMinutes(2), ct));
    }

    [Fact]
    public async Task Revoke_removes_the_session_for_every_store()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var c = await Store(db.DataSource).CreateAsync(_who, _t0, ct);
        await using var other = NpgsqlDataSource.Create(db.DataSource.ConnectionString);

        await Store(other).RevokeAsync(c.Session.Id, ct);

        Assert.Null(await Store(db.DataSource).ValidateAsync(c.CookieValue, _t0, ct));
    }

    [Fact]
    public async Task A_revoked_device_ends_the_session_for_good()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var rev = new FakeRevocation();
        var store = Store(db.DataSource, rev);
        var c = await store.CreateAsync(_who, _t0, ct);
        Assert.NotNull(await store.ValidateAsync(c.CookieValue, _t0.AddMinutes(1), ct));

        rev.RevokedDevices.Add(_who.DeviceId);
        Assert.Null(await store.ValidateAsync(c.CookieValue, _t0.AddMinutes(2), ct));
        rev.RevokedDevices.Clear();
        Assert.Null(await store.ValidateAsync(c.CookieValue, _t0.AddMinutes(3), ct));
    }

    [Fact]
    public async Task Create_sweeps_expired_sessions()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = Store(db.DataSource);
        await store.CreateAsync(_who, _t0, ct);
        await store.CreateAsync(_who, _t0, ct);

        await store.CreateAsync(_who, _t0.AddHours(1), ct);

        await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM admin_session");
        Assert.Equal(1L, await cmd.ExecuteScalarAsync(ct));
    }
}
