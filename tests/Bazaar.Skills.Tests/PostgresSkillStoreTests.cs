using Bazaar.Skills.Postgres;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Skills.Tests;

/// <summary>The Postgres store against a real database (skipped when no test PostgreSQL is available).</summary>
public sealed class PostgresSkillStoreTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;
    private static readonly string _digestA = new('a', 64);
    private static readonly string _digestB = new('b', 64);

    private static async Task MigrateAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        var assembly = typeof(SkillsPostgresManifest).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("0001_skills.sql", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        await using var cmd = ds.CreateCommand(await reader.ReadToEndAsync(ct));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static SkillVersion Version(string digest, SkillSourceTrust trust = SkillSourceTrust.External) =>
        new("alpha", digest, 10, trust, SkillState.Quarantined, "Does alpha.", null, null, DateTimeOffset.UtcNow);

    private static async Task<long> CountAsync(NpgsqlDataSource ds, string sql)
    {
        await using var cmd = ds.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(_ct))!;
    }

    [Fact]
    public async Task The_store_round_trips_a_version_and_refuses_a_duplicate_digest()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        await using var db = await PgTestDatabase.CreateAsync("skills", MigrateAsync, _ct);
        var store = new PostgresSkillStore(db.DataSource, TimeProvider.System);

        Assert.True(await store.AddVersionAsync(Version(_digestA), "owner", _ct));
        Assert.False(await store.AddVersionAsync(Version(_digestA), "owner", _ct));

        var found = (await store.FindAsync("alpha", _digestA, _ct))!;
        Assert.Equal(SkillState.Quarantined, found.State);
        Assert.Equal(SkillSourceTrust.External, found.SourceTrust);
        Assert.Equal("Does alpha.", found.Description);
        Assert.Single(await store.ListAsync("alpha", _ct));
    }

    [Fact]
    public async Task Approval_binds_the_digest_and_a_new_digest_revokes_it()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        await using var db = await PgTestDatabase.CreateAsync("skills", MigrateAsync, _ct);
        var store = new PostgresSkillStore(db.DataSource, TimeProvider.System);
        await store.AddVersionAsync(Version(_digestA), "owner", _ct);
        Assert.False(await store.TransitionAsync("alpha", _digestA, [SkillState.Reviewed], SkillState.Approved, "owner", "sig-1", _ct));
        Assert.True(await store.TransitionAsync("alpha", _digestA, [SkillState.Quarantined], SkillState.Reviewed, "owner", null, _ct));
        Assert.True(await store.TransitionAsync("alpha", _digestA, [SkillState.Reviewed], SkillState.Approved, "owner-1", "sig-1", _ct));

        var approved = (await store.FindApprovedAsync("alpha", _ct))!;
        Assert.Equal(_digestA, approved.Digest);
        Assert.Equal("owner-1", approved.ApprovedBy);
        Assert.Equal("sig-1", approved.ApprovedSignatureRef);

        await store.AddVersionAsync(Version(_digestB), "owner", _ct);

        Assert.Null(await store.FindApprovedAsync("alpha", _ct));
        Assert.Equal(SkillState.Revoked, (await store.FindAsync("alpha", _digestA, _ct))!.State);
        Assert.Equal(SkillState.Quarantined, (await store.FindAsync("alpha", _digestB, _ct))!.State);
    }

    [Fact]
    public async Task Every_state_change_writes_its_audit_row_in_the_same_transaction()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        await using var db = await PgTestDatabase.CreateAsync("skills", MigrateAsync, _ct);
        var store = new PostgresSkillStore(db.DataSource, TimeProvider.System);
        await store.AddVersionAsync(Version(_digestA), "owner", _ct);
        await store.TransitionAsync("alpha", _digestA, [SkillState.Quarantined], SkillState.Reviewed, "owner", null, _ct);
        await store.TransitionAsync("alpha", _digestA, [SkillState.Reviewed], SkillState.Approved, "owner", "sig", _ct);
        // A refused transition leaves no audit row.
        await store.TransitionAsync("alpha", _digestA, [SkillState.Quarantined], SkillState.Reviewed, "owner", null, _ct);
        await store.TransitionAsync("alpha", _digestA, [SkillState.Approved], SkillState.Revoked, "owner", null, _ct);

        var actions = (await store.ListAuditAsync("alpha", _ct)).Select(a => a.Action).ToArray();

        Assert.Equal(["register", "review", "approve", "revoke"], actions);
    }

    [Fact]
    public async Task The_database_refuses_an_approved_row_without_an_approver_or_a_second_approved_row()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        await using var db = await PgTestDatabase.CreateAsync("skills", MigrateAsync, _ct);
        var store = new PostgresSkillStore(db.DataSource, TimeProvider.System);
        await store.AddVersionAsync(Version(_digestA), "owner", _ct);

        await using (var cmd = db.DataSource.CreateCommand($"UPDATE skill_version SET state = 'approved' WHERE digest = '{_digestA}'"))
        {
            await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync(_ct));
        }

        await store.TransitionAsync("alpha", _digestA, [SkillState.Quarantined], SkillState.Reviewed, "o", null, _ct);
        await store.TransitionAsync("alpha", _digestA, [SkillState.Reviewed], SkillState.Approved, "o", "s", _ct);
        await using var second = db.DataSource.CreateCommand(
            $"INSERT INTO skill_version VALUES ('alpha', '{_digestB}', 1, 'owner', 'approved', NULL, 'o', 's', now())");
        await Assert.ThrowsAsync<PostgresException>(() => second.ExecuteNonQueryAsync(_ct));
    }

    [Fact]
    public async Task Grants_are_off_by_default_and_audited()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        await using var db = await PgTestDatabase.CreateAsync("skills", MigrateAsync, _ct);
        var store = new PostgresSkillStore(db.DataSource, TimeProvider.System);
        var agent = Guid.NewGuid();

        Assert.Empty(await store.ListGrantsAsync(agent, _ct));
        await store.GrantAsync(agent, "alpha", "owner", _ct);
        await store.GrantAsync(agent, "alpha", "owner", _ct);
        Assert.Equal(["alpha"], await store.ListGrantsAsync(agent, _ct));
        Assert.Empty(await store.ListGrantsAsync(Guid.NewGuid(), _ct));

        await store.UngrantAsync(agent, "alpha", "owner", _ct);
        Assert.Empty(await store.ListGrantsAsync(agent, _ct));
        Assert.Equal(["grant", "ungrant"], (await store.ListAuditAsync("alpha", _ct)).Select(a => a.Action).ToArray());
        Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM skill_grant"));
    }

    [Fact]
    public async Task The_service_flow_works_over_postgres()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        await using var db = await PgTestDatabase.CreateAsync("skills", MigrateAsync, _ct);
        using var f = new SkillsFixture(new PostgresSkillStore(db.DataSource, TimeProvider.System));

        var digest = await f.ApprovedAsync("alpha", SkillSourceTrust.External);
        var loaded = await f.Service.LoadAsync(SkillsFixture.Agent, "alpha", _ct);

        Assert.Equal(SkillLoadOutcome.Loaded, loaded.Outcome);
        Assert.Equal(digest, loaded.Digest);
        Assert.Contains(await f.Store.ListAuditAsync("alpha", _ct), a => a.Action == SkillAuditActions.Load && a.Digest == digest);
    }
}
