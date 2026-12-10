using Bazaar.Components.ManagedPostgres;
using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

public sealed class ApplicationRoleDb : PgFixture, IAsyncLifetime
{
    public override ValueTask InitializeAsync() => PgSource.IsUnsupportedHost ? ValueTask.CompletedTask : base.InitializeAsync();
}

/// <summary>Doc 42 section 6.4 and 6.8: the application role is a least-privilege login, and the grants after migrate follow what the migrations addressed.</summary>
public sealed class ApplicationRoleTests(ApplicationRoleDb db) : IClassFixture<ApplicationRoleDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class MemoryRoleStore(bool usable = true) : IManagedRolePasswordStore
    {
        public string? Password { get; private set; }

        public bool IsUsable => usable;

        public Task<string?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Password);

        public Task SaveAsync(string password, CancellationToken cancellationToken)
        {
            Password = password;
            return Task.CompletedTask;
        }
    }

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = await db.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    [Fact]
    public async Task The_role_has_no_elevated_right_and_a_rerun_keeps_its_password()
    {
        SkipWithoutDatabase();
        var role = "bazaar_host_t" + Guid.NewGuid().ToString("N")[..8];
        var store = new MemoryRoleStore();
        try
        {
            Assert.True(await ApplicationRoleProvisioner.EnsureAsync(db.ConnectionString, role, store, Ct));
            var first = store.Password;
            Assert.False(string.IsNullOrEmpty(first));
            Assert.False(await ApplicationRoleProvisioner.EnsureAsync(db.ConnectionString, role, store, Ct));
            Assert.Equal(first, store.Password);

            Assert.Equal(true, await ScalarAsync($"SELECT rolcanlogin AND NOT rolsuper AND NOT rolcreaterole AND NOT rolcreatedb AND NOT rolreplication AND NOT rolbypassrls FROM pg_roles WHERE rolname = '{role}'"));
            Assert.Equal(true, await ScalarAsync($"SELECT pg_has_role('{role}', 'bazaar_app', 'member')"));

            // The sealed password opens a connection as the role.
            var login = new NpgsqlConnectionStringBuilder(db.ConnectionString) { Username = role, Password = store.Password, Pooling = false }.ConnectionString;
            await using var connection = new NpgsqlConnection(login);
            await connection.OpenAsync(Ct);
        }
        finally
        {
            await ScalarAsync($"DROP ROLE IF EXISTS {role}");
        }
    }

    [Fact]
    public async Task A_host_without_a_usable_store_creates_no_role()
    {
        SkipWithoutDatabase();
        var role = "bazaar_host_t" + Guid.NewGuid().ToString("N")[..8];

        Assert.False(await ApplicationRoleProvisioner.EnsureAsync(db.ConnectionString, role, new MemoryRoleStore(usable: false), Ct));
        Assert.Equal(false, await ScalarAsync($"SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{role}')"));
    }

    [Fact]
    public async Task Grants_reach_only_the_objects_no_migration_addressed()
    {
        SkipWithoutDatabase();
        await ApplicationRoleProvisioner.EnsureAsync(db.ConnectionString, "bazaar_host_t" + Guid.NewGuid().ToString("N")[..8], new MemoryRoleStore(), Ct);
        await ScalarAsync("CREATE TABLE grant_plain (id int); CREATE TABLE grant_addressed (id int); REVOKE ALL ON grant_addressed FROM PUBLIC; REVOKE ALL ON grant_addressed FROM bazaar_app");

        await ApplicationRoleProvisioner.GrantUnaddressedAsync(db.ConnectionString, Ct);

        Assert.Equal(true, await ScalarAsync("SELECT has_table_privilege('bazaar_app', 'grant_plain', 'SELECT, INSERT, UPDATE, DELETE')"));
        Assert.Equal(false, await ScalarAsync("SELECT has_table_privilege('bazaar_app', 'grant_plain', 'TRUNCATE')"));
        Assert.Equal(false, await ScalarAsync("SELECT has_table_privilege('bazaar_app', 'grant_addressed', 'SELECT')"));
    }
}
