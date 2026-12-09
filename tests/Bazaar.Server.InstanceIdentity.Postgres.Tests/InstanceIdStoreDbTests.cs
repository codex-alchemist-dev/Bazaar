using System.Reflection;
using Bazaar.Server.InstanceIdentity.Postgres;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.InstanceIdentity.Postgres.Tests;

/// <summary>A database with <c>privacy_settings</c> (remote/0001) and this module's migration, run as <c>bazaar_app</c>.</summary>
public sealed class InstanceIdDb : PgFixture, IAsyncLifetime
{
    private NpgsqlDataSource? _app;

    /// <summary>Connections run as the runtime role, so a missing grant fails the test.</summary>
    public NpgsqlDataSource App => _app ?? throw new InvalidOperationException("InstanceIdDb is not initialised.");

    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        await PgRoles.EnsureNoLoginRoleAsync(DataSource, "bazaar_app");
        await RunAsync(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly, "Sql.remote.0001_pairing_auth.sql");
        await RunAsync(typeof(PostgresInstanceId).Assembly, "instance_identity.0001_privacy_settings_single_row.sql");

        var builder = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(ConnectionString) { NoResetOnClose = true }.ConnectionString);
        builder.UsePhysicalConnectionInitializer(
            conn => { using var c = new NpgsqlCommand("SET ROLE bazaar_app", conn); c.ExecuteNonQuery(); },
            async conn => { await using var c = new NpgsqlCommand("SET ROLE bazaar_app", conn); await c.ExecuteNonQueryAsync(); });
        _app = builder.Build();
    }

    private async Task RunAsync(Assembly assembly, string suffix)
    {
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith(suffix, StringComparison.Ordinal));
        await using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        await using var cmd = DataSource.CreateCommand(await reader.ReadToEndAsync());
        await cmd.ExecuteNonQueryAsync();
    }
}

/// <summary>The instance-id store on a real PostgreSQL, as the runtime role. Tests share one database, so they run in order inside one test.</summary>
public sealed class InstanceIdStoreDbTests(InstanceIdDb db) : IClassFixture<InstanceIdDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_id_is_created_once_is_a_uuidv7_and_never_changes()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var clear = db.DataSource.CreateCommand("DELETE FROM privacy_settings");
        await clear.ExecuteNonQueryAsync(Ct);
        var store = new PostgresInstanceId(db.App);

        Assert.Null(await store.GetAsync(Ct));

        var first = await store.EnsureAsync(Ct);
        Assert.True(Guid.TryParse(first, out var guid));
        Assert.Equal(7, guid.Version);
        Assert.Equal(first, await store.GetAsync(Ct));

        // A second store (a restart) and a repeated call return the same id and add no row.
        Assert.Equal(first, await new PostgresInstanceId(db.App).EnsureAsync(Ct));
        Assert.Equal(first, await store.EnsureAsync(Ct));
        await using var count = db.DataSource.CreateCommand("SELECT count(*) FROM privacy_settings");
        Assert.Equal(1L, await count.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Racing_callers_all_get_the_one_stored_id()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var clear = db.DataSource.CreateCommand("DELETE FROM privacy_settings");
        await clear.ExecuteNonQueryAsync(Ct);

        var ids = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => new PostgresInstanceId(db.App).EnsureAsync(Ct), Ct)));

        Assert.Single(ids.Distinct(StringComparer.Ordinal));
        await using var count = db.DataSource.CreateCommand("SELECT count(*) FROM privacy_settings");
        Assert.Equal(1L, await count.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task The_table_cannot_hold_a_second_row_and_the_runtime_role_cannot_change_or_delete_the_id()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await new PostgresInstanceId(db.App).EnsureAsync(Ct);

        await using var second = db.DataSource.CreateCommand("INSERT INTO privacy_settings (instance_id) VALUES ('another')");
        await Assert.ThrowsAsync<PostgresException>(() => second.ExecuteNonQueryAsync(Ct));

        await using var update = db.App.CreateCommand("UPDATE privacy_settings SET instance_id = 'changed'");
        await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync(Ct));
        await using var delete = db.App.CreateCommand("DELETE FROM privacy_settings");
        await Assert.ThrowsAsync<PostgresException>(() => delete.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task Without_a_reachable_database_both_calls_throw()
    {
        await using var dead = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x;Timeout=1;Command Timeout=1");
        var store = new PostgresInstanceId(dead);
        await Assert.ThrowsAnyAsync<Exception>(() => store.GetAsync(Ct));
        await Assert.ThrowsAnyAsync<Exception>(() => store.EnsureAsync(Ct));
    }
}
