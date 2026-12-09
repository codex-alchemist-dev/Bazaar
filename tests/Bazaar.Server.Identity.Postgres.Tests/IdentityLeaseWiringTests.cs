using System.Collections.Immutable;
using System.Security.Cryptography;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Identity.Postgres;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Approvals.Db;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Db;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres.Tests;

/// <summary>
/// The Identity component and its Postgres provider hand out leases with nothing from the host but the agent state reader (doc 14,
/// "Access flow"): the credential directory comes from the provider, the audit sink from the shared audit log and Tier 2 requests are
/// filed through <see cref="Bazaar.Server.Security.Approvals.IOwnerApprovalEnqueuer"/>.
/// </summary>
public sealed class IdentityLeaseWiringTests
{
    private static Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        new MigrationRunner(dataSource).MigrateAsync(
            new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly), MigrateCommand.CurrentProvider(), ct);

    [Fact]
    public void The_identity_service_resolves_with_the_real_directory_and_the_shared_audit_log()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused"));
        services.AddSingleton<IAuditLog>(new MemoryAudit());
        services.AddSingleton<IAgentStateReader>(new CleanAgents());
        new IdentityComponent().AddServices(services, configuration);
        new IdentityPostgresComponent().AddServices(services, configuration);

        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresCredentialDirectory>(provider.GetRequiredService<ICredentialDirectory>());
        Assert.IsType<AuditLogIdentityAudit>(provider.GetRequiredService<IIdentityAudit>());
        Assert.NotNull(provider.GetRequiredService<IIdentityService>());
    }

    [Fact]
    public async Task Without_an_approval_store_a_tier_2_request_is_denied_and_a_tier_1_request_still_works()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        var directory = new InMemoryCredentialDirectory();
        directory.Add("agent-a", "github", new CredentialId(Guid.NewGuid()));
        services.AddSingleton<ICredentialDirectory>(directory);
        // Without the Postgres provider the component's own lease store is a degraded stand-in that refuses; this test is about the
        // missing approval store, so the lease store is the in-memory one.
        services.AddSingleton<ICredentialLeaseStore>(new InMemoryCredentialLeaseStore(TimeProvider.System));
        services.AddSingleton<IAuditLog>(new MemoryAudit());
        services.AddSingleton<IAgentStateReader>(new CleanAgents());
        new IdentityComponent().AddServices(services, configuration);
        using var provider = services.BuildServiceProvider();
        var identity = provider.GetRequiredService<IIdentityService>();

        Assert.IsType<Denied>(await identity.RequestAccessAsync(new AccessRequest("agent-a", "github", "write_comment", "reply"), TestContext.Current.CancellationToken));
        Assert.IsType<Granted>(await identity.RequestAccessAsync(new AccessRequest("agent-a", "github", "read_issues", "triage"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_lease_resolves_through_the_real_directory_and_a_tier_2_request_lands_in_the_approval_queue()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("idwire", MigrateAsync, ct);
        var agent = Guid.NewGuid().ToString();
        await InsertCredentialAsync(db.DataSource, agent, "github", ct);

        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        services.AddSingleton(db.DataSource);
        services.AddBazaarAuditLogPostgres(db.DataSource);
        services.AddSingleton<IApprovalStore>(new PostgresApprovalStore(db.DataSource, new PassthroughSealer()));
        services.AddSingleton<IRateBucketStore, InMemoryRateBucketStore>();
        services.AddSingleton<IOwnerApprovalEnqueuer>(sp => new OwnerApprovalEnqueuer(sp.GetRequiredService<IApprovalStore>(), sp.GetRequiredService<IRateBucketStore>()));
        services.AddSingleton<IAgentStateReader>(new CleanAgents());
        services.AddBazaarPostgresCredentialLeases();
        new IdentityComponent().AddServices(services, configuration);
        new IdentityPostgresComponent().AddServices(services, configuration);
        using var provider = services.BuildServiceProvider();
        var identity = provider.GetRequiredService<IIdentityService>();

        var granted = Assert.IsType<Granted>(await identity.RequestAccessAsync(new AccessRequest(agent, "github", "read_issues", "triage"), ct));
        var needs = Assert.IsType<NeedsApproval>(await identity.RequestAccessAsync(new AccessRequest(agent, "github", "write_comment", "reply"), ct));

        Assert.NotNull(await provider.GetRequiredService<ICredentialLeaseStore>().GetAsync(granted.Lease, agent, ct));
        var row = await provider.GetRequiredService<IApprovalStore>().GetAsync(needs.ApprovalId, ct);
        Assert.NotNull(row);
        Assert.Equal(ApprovalStatus.Pending, row.Status);
        Assert.Equal(agent, row.AgentId);
        await using var audit = db.DataSource.CreateCommand("SELECT count(*) FROM audit_log WHERE kind = 'lease.issued'");
        Assert.Equal(1L, (long)(await audit.ExecuteScalarAsync(ct))!);
    }

    private static async Task InsertCredentialAsync(NpgsqlDataSource dataSource, string soulId, string service, CancellationToken ct)
    {
        var dek = Guid.NewGuid();
        await using (var dekCmd = dataSource.CreateCommand(
            "INSERT INTO soul_dek (dek_id, scope, wrapped_dek, kek_id) VALUES ($1, 'test', $2, 'kek-1')"))
        {
            dekCmd.Parameters.AddWithValue(dek);
            dekCmd.Parameters.AddWithValue(RandomNumberGenerator.GetBytes(32));
            await dekCmd.ExecuteNonQueryAsync(ct);
        }

        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO credential (credential_id, soul_id, service, kind, handle, ciphertext, nonce, dek_id, tier, status) " +
            "VALUES ($1, $2, $3, 'oauth', 'handle', $4, $5, $6, 'ordinary', 'active')");
        cmd.Parameters.AddWithValue(Guid.NewGuid());
        cmd.Parameters.AddWithValue(soulId);
        cmd.Parameters.AddWithValue(service);
        cmd.Parameters.AddWithValue(RandomNumberGenerator.GetBytes(16));
        cmd.Parameters.AddWithValue(RandomNumberGenerator.GetBytes(12));
        cmd.Parameters.AddWithValue(dek);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private sealed class CleanAgents : IAgentStateReader
    {
        public SessionTaint TaintFor(string agentId) => new(TaintState.Clean, ImmutableArray<TaintSource>.Empty);

        public bool IsQuarantined(string agentId) => false;
    }

    private sealed class MemoryAudit : IAuditLog
    {
        public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => Task.CompletedTask;
    }
}

/// <summary>A pass-through sealer: this wiring test does not check sealing, only that the approval store is composed. The seal itself is tested in the Security approval store tests.</summary>
internal sealed class PassthroughSealer : Bazaar.Server.ColumnSeal.IColumnSealer
{
    public ValueTask<Bazaar.Server.ColumnSeal.SealedColumnValue> SealAsync(ReadOnlyMemory<byte> plaintext, Bazaar.Server.ColumnSeal.ColumnSealContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new Bazaar.Server.ColumnSeal.SealedColumnValue(plaintext.ToArray(), new byte[12], Guid.Empty));

    public ValueTask<byte[]> OpenAsync(Bazaar.Server.ColumnSeal.SealedColumnValue sealedValue, Bazaar.Server.ColumnSeal.ColumnSealContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(sealedValue.Ciphertext.ToArray());
}
