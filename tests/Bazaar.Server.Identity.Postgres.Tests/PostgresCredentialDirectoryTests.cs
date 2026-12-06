using System.Security.Cryptography;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Identity.Postgres;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres.Tests;

public sealed class PostgresCredentialDirectoryTests
{
    private static Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        new MigrationRunner(dataSource).MigrateAsync(
            new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly), MigrateCommand.CurrentProvider(), ct);

    /// <summary>
    /// Inserts a credential row with its data key row first, as the schema requires. A null <paramref name="soulId"/> is an
    /// install-scope row. Every row gets its own handle, because one active handle per service and scope is unique.
    /// </summary>
    private static async Task<CredentialId> InsertCredentialAsync(
        NpgsqlDataSource dataSource,
        string? soulId,
        string service,
        string kind,
        string status,
        DateTimeOffset createdAt,
        DateTimeOffset? expiresAt,
        CancellationToken ct)
    {
        var dek = Guid.NewGuid();
        await using (var dekCmd = dataSource.CreateCommand(
            "INSERT INTO soul_dek (dek_id, scope, wrapped_dek, kek_id) VALUES ($1, $3, $2, 'kek-1')"))
        {
            dekCmd.Parameters.AddWithValue(dek);
            dekCmd.Parameters.AddWithValue(RandomNumberGenerator.GetBytes(32));
            // soul_dek allows one live key per scope, so each credential's key gets its own scope.
            dekCmd.Parameters.AddWithValue("test-" + dek.ToString("N"));
            await dekCmd.ExecuteNonQueryAsync(ct);
        }

        var credential = Guid.NewGuid();
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO credential (credential_id, soul_id, service, kind, handle, ciphertext, nonce, dek_id, tier, status, created_at, expires_at) " +
            "VALUES ($1, $2, $3, $4, $5, $6, $7, $8, 'ordinary', $9, $10, $11)");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = credential });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = soulId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = service });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kind });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = $"handle-{Guid.NewGuid():N}" });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = RandomNumberGenerator.GetBytes(16) });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = RandomNumberGenerator.GetBytes(12) });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = dek });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = status });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = createdAt });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = expiresAt });
        await cmd.ExecuteNonQueryAsync(ct);
        return new CredentialId(credential);
    }

    private static Task<CredentialId> InsertActiveAsync(NpgsqlDataSource dataSource, string agent, string service, CancellationToken ct) =>
        InsertCredentialAsync(dataSource, agent, service, "app_key", "active", DateTimeOffset.UtcNow.AddMinutes(-10), null, ct);

    [Fact]
    public async Task Finds_an_active_agent_credential()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("directory", MigrateAsync, ct);
        var agent = Guid.NewGuid().ToString();
        var credential = await InsertActiveAsync(db.DataSource, agent, "github", ct);

        var found = await new PostgresCredentialDirectory(db.DataSource).FindCredentialAsync(agent, "github", ct);

        Assert.Equal(credential, found);
    }

    [Fact]
    public async Task Returns_null_for_another_agent()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("directory", MigrateAsync, ct);
        await InsertActiveAsync(db.DataSource, Guid.NewGuid().ToString(), "github", ct);

        var found = await new PostgresCredentialDirectory(db.DataSource).FindCredentialAsync(Guid.NewGuid().ToString(), "github", ct);

        Assert.Null(found);
    }

    [Fact]
    public async Task Returns_null_for_another_service()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("directory", MigrateAsync, ct);
        var agent = Guid.NewGuid().ToString();
        await InsertActiveAsync(db.DataSource, agent, "github", ct);

        var found = await new PostgresCredentialDirectory(db.DataSource).FindCredentialAsync(agent, "gitlab", ct);

        Assert.Null(found);
    }

    [Theory]
    [InlineData("rotated")]
    [InlineData("revoked")]
    public async Task Returns_null_for_a_rotated_or_revoked_credential(string status)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("directory", MigrateAsync, ct);
        var agent = Guid.NewGuid().ToString();
        await InsertCredentialAsync(db.DataSource, agent, "github", "app_key", status, DateTimeOffset.UtcNow.AddMinutes(-10), null, ct);

        var found = await new PostgresCredentialDirectory(db.DataSource).FindCredentialAsync(agent, "github", ct);

        Assert.Null(found);
    }

    [Fact]
    public async Task Returns_null_for_an_expired_credential()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("directory", MigrateAsync, ct);
        var agent = Guid.NewGuid().ToString();
        var now = DateTimeOffset.UtcNow;
        await InsertCredentialAsync(db.DataSource, agent, "github", "app_key", "active", now.AddHours(-2), now.AddHours(-1), ct);

        var found = await new PostgresCredentialDirectory(db.DataSource).FindCredentialAsync(agent, "github", ct);

        Assert.Null(found);
    }

    [Fact]
    public async Task Returns_null_for_an_owner_class_credential()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("directory", MigrateAsync, ct);
        var agent = Guid.NewGuid().ToString();
        await InsertCredentialAsync(db.DataSource, agent, "github", "owner", "active", DateTimeOffset.UtcNow.AddMinutes(-10), null, ct);

        var found = await new PostgresCredentialDirectory(db.DataSource).FindCredentialAsync(agent, "github", ct);

        Assert.Null(found);
    }

    [Fact]
    public async Task Returns_null_for_an_install_scope_credential()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("directory", MigrateAsync, ct);
        var agent = Guid.NewGuid().ToString();
        await InsertCredentialAsync(db.DataSource, null, "github", "app_key", "active", DateTimeOffset.UtcNow.AddMinutes(-10), null, ct);

        var found = await new PostgresCredentialDirectory(db.DataSource).FindCredentialAsync(agent, "github", ct);

        Assert.Null(found);
    }

    [Fact]
    public async Task Picks_the_newest_of_two_matching_credentials()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("directory", MigrateAsync, ct);
        var agent = Guid.NewGuid().ToString();
        var now = DateTimeOffset.UtcNow;
        await InsertCredentialAsync(db.DataSource, agent, "github", "app_key", "active", now.AddHours(-3), null, ct);
        var newest = await InsertCredentialAsync(db.DataSource, agent, "github", "app_key", "active", now.AddHours(-1), null, ct);

        var found = await new PostgresCredentialDirectory(db.DataSource).FindCredentialAsync(agent, "github", ct);

        Assert.Equal(newest, found);
    }

    [Fact]
    public void The_component_registers_the_postgres_credential_directory()
    {
        var services = new ServiceCollection();
        new IdentityPostgresComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused"));

        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresCredentialDirectory>(provider.GetRequiredService<ICredentialDirectory>());
    }
}
