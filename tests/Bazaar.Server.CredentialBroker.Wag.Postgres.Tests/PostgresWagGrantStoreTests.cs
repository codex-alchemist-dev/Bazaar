using Bazaar.Testing.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Wag.Postgres.Tests;

/// <summary>Database tests: a real PostgreSQL (BAZAAR_TEST_PG or a Testcontainers container), skipped where none is available, as the sibling Postgres modules do.</summary>
public sealed class PostgresWagGrantStoreTests
{
    private const string _skipReason = "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.";

    private static WagGrantDetail Detail(bool nickname = false) => new(
        "https://as.example.test", new Uri("https://as.example.test/token"), ["https://rs.example.test/api"], ["repo:read", "issues:write"], nickname, false);

    private static async Task InsertBaseGrantAsync(NpgsqlDataSource ds, Guid id, string agent, string service, bool revoked, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand(
            "INSERT INTO broker_agent_grant (grant_id, agent_id, service, credential_kind, installation_id, repositories, permissions, granted_at, granted_approval, revoked_at, revoked_approval) " +
            "VALUES ($1, $2, $3, 'oauth', 0, '[]'::jsonb, '{}'::jsonb, now(), $4, $5, $6)");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agent });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = service });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = Guid.NewGuid() });
        cmd.Parameters.Add(new NpgsqlParameter { Value = revoked ? DateTime.UtcNow : DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz });
        cmd.Parameters.Add(new NpgsqlParameter { Value = revoked ? Guid.NewGuid() : DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    [Fact]
    public async Task A_saved_detail_is_read_back_through_the_active_base_grant()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await WagDatabase.CreateAsync(ct);
        var id = Guid.NewGuid();
        await InsertBaseGrantAsync(db.DataSource, id, "agent-1", "as-one", revoked: false, ct);
        var store = new PostgresWagGrantStore(db.DataSource);

        await store.SaveAsync(id, Detail(nickname: true), ct);
        var read = await new PostgresWagGrantStore(db.DataSource).GetAsync("agent-1", "as-one", ct);

        Assert.NotNull(read);
        Assert.Equal("https://as.example.test", read.AsIssuer);
        Assert.Equal("https://as.example.test/token", read.TokenEndpoint.AbsoluteUri);
        Assert.Equal(["https://rs.example.test/api"], read.Resources);
        Assert.Equal(["repo:read", "issues:write"], read.Scopes);
        Assert.True(read.IncludeNickname);
        Assert.False(read.IncludeRoles);
    }

    [Fact]
    public async Task Saving_again_replaces_the_detail_and_keeps_one_row()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await WagDatabase.CreateAsync(ct);
        var id = Guid.NewGuid();
        await InsertBaseGrantAsync(db.DataSource, id, "agent-1", "as-one", revoked: false, ct);
        var store = new PostgresWagGrantStore(db.DataSource);

        await store.SaveAsync(id, Detail(), ct);
        await store.SaveAsync(id, Detail() with { Scopes = ["repo:read"] }, ct);

        Assert.Equal(["repo:read"], (await store.GetAsync("agent-1", "as-one", ct))!.Scopes);
        await using var count = db.DataSource.CreateCommand("SELECT count(*) FROM broker_wag_grant_detail");
        Assert.Equal(1L, await count.ExecuteScalarAsync(ct));
    }

    [Fact]
    public async Task No_base_grant_or_a_revoked_one_has_no_detail_and_another_agent_sees_nothing()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await WagDatabase.CreateAsync(ct);
        var live = Guid.NewGuid();
        var dead = Guid.NewGuid();
        await InsertBaseGrantAsync(db.DataSource, live, "agent-1", "as-one", revoked: false, ct);
        await InsertBaseGrantAsync(db.DataSource, dead, "agent-1", "as-two", revoked: true, ct);
        var store = new PostgresWagGrantStore(db.DataSource);
        await store.SaveAsync(live, Detail(), ct);
        await store.SaveAsync(dead, Detail(), ct);
        await store.SaveAsync(Guid.NewGuid(), Detail(), ct);

        Assert.NotNull(await store.GetAsync("agent-1", "as-one", ct));
        Assert.Null(await store.GetAsync("agent-1", "as-two", ct));
        Assert.Null(await store.GetAsync("agent-2", "as-one", ct));
        Assert.Null(await store.GetAsync("agent-1", "as-unknown", ct));
    }

    [Fact]
    public async Task A_database_failure_throws_so_the_handler_refuses()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await WagDatabase.CreateAsync(ct);
        var broken = new PostgresWagGrantStore(new NpgsqlDataSourceBuilder("Host=127.0.0.1;Port=1;Timeout=1;Command Timeout=1").Build());

        await Assert.ThrowsAnyAsync<Exception>(() => broken.GetAsync("agent-1", "as-one", ct));
    }

    [Fact]
    public async Task Without_a_data_source_the_registration_is_the_fail_closed_stand_in()
    {
        var services = new ServiceCollection();
        services.AddBazaarCredentialBrokerWagPostgres();
        await using var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<IWagGrantStore>();

        Assert.IsType<UnavailableWagGrantStore>(store);
        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(() => store.GetAsync("a", "b", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_manifest_is_optional_and_names_its_migration_namespace()
    {
        Assert.False(CredentialBrokerWagPostgresComponent.ManifestDefinition.EnabledByDefault);
        Assert.Equal("credential_broker_wag_postgres", CredentialBrokerWagPostgresComponent.ManifestDefinition.MigrationNamespace);
    }
}
