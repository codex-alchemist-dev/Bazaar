using Bazaar.Server.Identity;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Postgres.Tests;

/// <summary>Database tests: a real PostgreSQL (BAZAAR_TEST_PG or a Testcontainers container), as the sibling Postgres modules use.</summary>
public sealed class PostgresStoreTests
{
    private const string _skipReason = "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.";

    private static AgentGrant Grant(long installation = 1, params string[] repos) =>
        new(CredentialKind.AppKey, installation, repos.Length == 0 ? ["repo"] : repos, new Dictionary<string, string> { ["contents"] = "read" });

    [Fact]
    public async Task A_revocation_survives_a_new_store_and_a_repeat_keeps_one_row()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);
        var lease = new LeaseId(Guid.NewGuid());
        var secret = new CredentialId(Guid.NewGuid());

        await new PostgresBrokerRevocationStore(db.DataSource, new TestSealer()).RevokeLeaseAsync(lease, ct);
        await new PostgresBrokerRevocationStore(db.DataSource, new TestSealer()).RevokeLeaseAsync(lease, ct);
        var store = new PostgresBrokerRevocationStore(db.DataSource, new TestSealer());

        Assert.True(await store.IsLeaseRevokedAsync(lease, ct));
        Assert.False(await store.IsLeaseRevokedAsync(new LeaseId(Guid.NewGuid()), ct));
        Assert.False(await store.IsSecretRevokedAsync(new CredentialId(lease.Value), ct));
        await store.RevokeSecretAsync(secret, ct);
        Assert.True(await store.IsSecretRevokedAsync(secret, ct));
        Assert.False(await store.IsLeaseRevokedAsync(new LeaseId(secret.Value), ct));
        await using var count = db.DataSource.CreateCommand("SELECT count(*) FROM broker_revocation");
        Assert.Equal(2L, await count.ExecuteScalarAsync(ct));
    }

    [Fact]
    public async Task Revocation_rows_cannot_be_updated_or_deleted()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);
        await new PostgresBrokerRevocationStore(db.DataSource, new TestSealer()).RevokeLeaseAsync(new LeaseId(Guid.NewGuid()), ct);

        await using var update = db.DataSource.CreateCommand("UPDATE broker_revocation SET reason = 'x'");
        await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync(ct));
        await using var delete = db.DataSource.CreateCommand("DELETE FROM broker_revocation");
        await Assert.ThrowsAsync<PostgresException>(() => delete.ExecuteNonQueryAsync(ct));
    }

    [Fact]
    public async Task A_store_error_throws_and_never_answers_not_revoked()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);
        await using var broken = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=none;Timeout=1;Command Timeout=1;Pooling=false");

        await Assert.ThrowsAnyAsync<Exception>(() => new PostgresBrokerRevocationStore(broken, new TestSealer()).IsLeaseRevokedAsync(new LeaseId(Guid.NewGuid()), ct));
        await Assert.ThrowsAnyAsync<Exception>(() => new PostgresRotationStateStore(broken).GetLastRotatedAsync("x", ct));
    }

    [Fact]
    public async Task Rotation_state_is_none_then_remembered_and_updated()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);
        var store = new PostgresRotationStateStore(db.DataSource);
        var first = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

        Assert.Null(await store.GetLastRotatedAsync("github-app-key", ct));
        await store.SetLastRotatedAsync("github-app-key", first, ct);
        await store.SetLastRotatedAsync("secret-scope-key", first.AddDays(1), ct);
        Assert.Equal(first, await new PostgresRotationStateStore(db.DataSource).GetLastRotatedAsync("github-app-key", ct));
        await store.SetLastRotatedAsync("github-app-key", first.AddDays(2), ct);

        Assert.Equal(first.AddDays(2), await store.GetLastRotatedAsync("github-app-key", ct));
        Assert.Equal(first.AddDays(1), await store.GetLastRotatedAsync("secret-scope-key", ct));
    }

    [Fact]
    public async Task A_grant_is_written_read_audited_and_replaced_keeping_history()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);
        var audit = new RecordingAudit();
        var store = new PostgresAgentGrantStore(db.DataSource, audit, BrokerSeal.Shared);
        var approval = Guid.NewGuid();

        Assert.Null(await store.GetGrantAsync("agent-1", "github", ct));
        await store.GrantAsync("agent-1", "github", Grant(5, "b", "a"), approval, ct);
        var read = await store.GetGrantAsync("agent-1", "github", ct);

        Assert.NotNull(read);
        Assert.Equal(CredentialKind.AppKey, read.CredentialKind);
        Assert.Equal(5, read.InstallationId);
        Assert.Equal(["a", "b"], read.Repositories.Order());
        Assert.Equal("read", read.Permissions["contents"]);
        Assert.Null(await store.GetGrantAsync("agent-2", "github", ct));
        Assert.Null(await store.GetGrantAsync("agent-1", "other", ct));
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(PostgresAgentGrantStore.GrantedKind, entry.Kind);
        Assert.Contains(approval.ToString("D"), entry.Payload, StringComparison.Ordinal);

        await store.GrantAsync("agent-1", "github", Grant(6, "c"), Guid.NewGuid(), ct);

        Assert.Equal(6, (await store.GetGrantAsync("agent-1", "github", ct))!.InstallationId);
        await using var count = db.DataSource.CreateCommand("SELECT count(*) FROM broker_agent_grant WHERE agent_id = 'agent-1'");
        Assert.Equal(2L, await count.ExecuteScalarAsync(ct));
    }

    [Fact]
    public async Task Revoking_a_grant_removes_it_audits_it_and_reports_none_when_absent()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);
        var audit = new RecordingAudit();
        var store = new PostgresAgentGrantStore(db.DataSource, audit, BrokerSeal.Shared);
        await store.GrantAsync("agent-1", "github", Grant(), Guid.NewGuid(), ct);

        Assert.True(await store.RevokeGrantAsync("agent-1", "github", Guid.NewGuid(), ct));
        Assert.False(await store.RevokeGrantAsync("agent-1", "github", Guid.NewGuid(), ct));

        Assert.Null(await store.GetGrantAsync("agent-1", "github", ct));
        Assert.Equal([PostgresAgentGrantStore.GrantedKind, PostgresAgentGrantStore.RevokedKind], audit.Entries.Select(e => e.Kind));
    }

    [Fact]
    public async Task The_database_refuses_an_owner_class_grant_row_even_when_written_directly()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);

        await using var cmd = db.DataSource.CreateCommand(
            "INSERT INTO broker_agent_grant (grant_id, agent_id, service, credential_kind, installation_id, repositories, permissions, granted_at, granted_approval) " +
            "VALUES (gen_random_uuid(), 'a', 's', 'owner', 0, '[]', '{}', now(), gen_random_uuid())");

        var error = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync(ct));
        Assert.Equal("23514", error.SqlState);
    }

    [Fact]
    public async Task A_refused_grant_writes_nothing_and_no_audit()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);
        var audit = new RecordingAudit();
        var store = new PostgresAgentGrantStore(db.DataSource, audit, BrokerSeal.Shared);

        await Assert.ThrowsAsync<ArgumentException>(() => store.GrantAsync(
            "agent-1", "github", new AgentGrant(CredentialKind.Owner, 1, ["r"], new Dictionary<string, string>()), Guid.NewGuid(), ct));

        Assert.Empty(audit.Entries);
        Assert.Null(await store.GetGrantAsync("agent-1", "github", ct));
    }
}
