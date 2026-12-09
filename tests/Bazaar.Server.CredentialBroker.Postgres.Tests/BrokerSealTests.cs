using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Backfill;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.CredentialBroker.Rotation;
using Bazaar.Server.Identity;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Postgres.Tests;

/// <summary>
/// broker_rotation_candidate.detail (class A) and broker_agent_grant.repositories (class C) are sealed (doc 63 section 9): stored as ciphertext,
/// read back as text, bound to their row, readable beside old plain rows, and sealed in place by the resumable backfill.
/// </summary>
public sealed class BrokerSealTests
{
    private const string _skipReason = "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.";
    private const string _noteCanary = "CANARY-broker-note-5521";
    private const string _repoCanary = "CANARY-broker-repo-8830";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AgentGrant Grant(params string[] repos) =>
        new(CredentialKind.AppKey, 7, repos, new Dictionary<string, string> { ["contents"] = "read" });

    private static PostgresRotationCandidateLog Log(NpgsqlDataSource ds, IColumnSealer? sealer = null) => new(ds, TimeProvider.System, sealer ?? BrokerSeal.Shared);

    private static PostgresAgentGrantStore Grants(NpgsqlDataSource ds, IColumnSealer? sealer = null) => new(ds, new RecordingAudit(), sealer ?? BrokerSeal.Shared);

    private static async Task ExecAsync(NpgsqlDataSource ds, string sql, params object[] args)
    {
        await using var cmd = ds.CreateCommand(sql);
        foreach (var a in args)
            cmd.Parameters.AddWithValue(a);
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> CountAsync(NpgsqlDataSource ds, string sql)
    {
        await using var cmd = ds.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task A_candidate_note_is_stored_as_ciphertext_and_read_back_as_text()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        var log = Log(db.DataSource);

        await log.RecordAsync("secret-scope-key", "c1", RotationCandidateState.Staged, _noteCanary, Ct);
        await log.RecordAsync("secret-scope-key", "c2", RotationCandidateState.Staged, null, Ct);

        await using (var cmd = db.DataSource.CreateCommand("SELECT detail, detail_ct, detail_nonce, detail_key_id FROM broker_rotation_candidate WHERE candidate_id = 'c1'"))
        await using (var reader = await cmd.ExecuteReaderAsync(Ct))
        {
            Assert.True(await reader.ReadAsync(Ct));
            Assert.True(reader.IsDBNull(0));
            Assert.DoesNotContain(_noteCanary, Encoding.Latin1.GetString(reader.GetFieldValue<byte[]>(1)), StringComparison.Ordinal);
            Assert.False(reader.IsDBNull(2));
            Assert.False(reader.IsDBNull(3));
        }

        // A candidate with no note has no ciphertext either.
        Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM broker_rotation_candidate WHERE candidate_id = 'c2' AND detail IS NULL AND detail_ct IS NULL"));
        var open = await log.ListOpenAsync("secret-scope-key", Ct);
        Assert.Equal(_noteCanary, open.Single(r => r.CandidateId == "c1").Detail);
        Assert.Null(open.Single(r => r.CandidateId == "c2").Detail);

        // A second record of the same candidate replaces the sealed note, and a plain old note never lingers beside it.
        await log.RecordAsync("secret-scope-key", "c1", RotationCandidateState.Activated, "dpapi", Ct);
        Assert.Equal("dpapi", (await log.GetLatestActivatedAsync("secret-scope-key", Ct))?.Detail);
    }

    [Fact]
    public async Task A_note_over_200_characters_is_refused_before_anything_is_written()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);

        await Assert.ThrowsAsync<ArgumentException>(() => Log(db.DataSource).RecordAsync("c", "i", RotationCandidateState.Staged, new string('x', 201), Ct));

        Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM broker_rotation_candidate"));
    }

    [Fact]
    public async Task A_sealed_note_moved_to_another_candidate_fails_closed()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        var log = Log(db.DataSource);
        await log.RecordAsync("secret-scope-key", "c1", RotationCandidateState.Staged, _noteCanary, Ct);
        await ExecAsync(db.DataSource, "UPDATE broker_rotation_candidate SET candidate_id = 'c9'");

        await Assert.ThrowsAsync<ColumnSealException>(() => log.ListOpenAsync("secret-scope-key", Ct));
    }

    [Fact]
    public async Task The_candidate_table_refuses_a_row_with_both_forms_or_a_partial_seal()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);

        await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(db.DataSource,
            "INSERT INTO broker_rotation_candidate (secret_class, candidate_id, state, detail, created_at, updated_at, detail_ct, detail_nonce, detail_key_id) " +
            "VALUES ('c', 'both', 'staged', 'x', now(), now(), '\\x00', '\\x00', gen_random_uuid())"));
        await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(db.DataSource,
            "INSERT INTO broker_rotation_candidate (secret_class, candidate_id, state, created_at, updated_at, detail_ct) VALUES ('c', 'partial', 'staged', now(), now(), '\\x00')"));
    }

    [Fact]
    public async Task Old_plain_and_new_sealed_candidates_read_together_and_the_backfill_seals_the_plain_ones()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        var log = Log(db.DataSource);
        for (var i = 0; i < 5; i++)
        {
            await ExecAsync(db.DataSource,
                "INSERT INTO broker_rotation_candidate (secret_class, candidate_id, state, detail, created_at, updated_at) VALUES ('secret-scope-key', $1, 'staged', $2, now(), now())",
                "old" + i, _noteCanary + i);
        }

        await log.RecordAsync("secret-scope-key", "new", RotationCandidateState.Staged, _noteCanary + "new", Ct);

        var mixed = await log.ListOpenAsync("secret-scope-key", Ct);
        Assert.Equal(6, mixed.Count);
        Assert.Equal(Enumerable.Range(0, 5).Select(i => _noteCanary + i).Append(_noteCanary + "new").Order(), mixed.Select(r => r.Detail!).Order());

        Assert.Equal(5, await ColumnBackfill.RunAsync(db.DataSource, BrokerSeal.Shared, PostgresRotationCandidateLog.BackfillSpec, batchSize: 2, Ct));
        Assert.Equal(0, await ColumnBackfill.RunAsync(db.DataSource, BrokerSeal.Shared, PostgresRotationCandidateLog.BackfillSpec, batchSize: 2, Ct));

        Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM broker_rotation_candidate WHERE detail IS NOT NULL OR detail_ct IS NULL"));
        var after = await log.ListOpenAsync("secret-scope-key", Ct);
        Assert.Equal(mixed.Select(r => r.Detail!).Order(), after.Select(r => r.Detail!).Order());
    }

    [Fact]
    public async Task A_grant_stores_the_repositories_as_ciphertext_and_reads_them_back()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        var store = Grants(db.DataSource);

        await store.GrantAsync("agent-1", "github", Grant("zeta-" + _repoCanary, "alpha"), Guid.NewGuid(), Ct);

        await using (var cmd = db.DataSource.CreateCommand("SELECT repositories::text, repositories_ct, repositories_nonce, repositories_key_id FROM broker_agent_grant"))
        await using (var reader = await cmd.ExecuteReaderAsync(Ct))
        {
            Assert.True(await reader.ReadAsync(Ct));
            Assert.True(reader.IsDBNull(0));
            Assert.DoesNotContain(_repoCanary, Encoding.Latin1.GetString(reader.GetFieldValue<byte[]>(1)), StringComparison.Ordinal);
            Assert.False(reader.IsDBNull(2));
            Assert.False(reader.IsDBNull(3));
        }

        var read = await store.GetGrantAsync("agent-1", "github", Ct);
        Assert.Equal(["alpha", "zeta-" + _repoCanary], read!.Repositories);

        // A replacement retires the sealed row and writes a new sealed one; the lookup still finds only the active grant.
        await store.GrantAsync("agent-1", "github", Grant("only"), Guid.NewGuid(), Ct);
        Assert.Equal(["only"], (await store.GetGrantAsync("agent-1", "github", Ct))!.Repositories);
        Assert.Equal(2L, await CountAsync(db.DataSource, "SELECT count(*) FROM broker_agent_grant WHERE repositories IS NULL AND repositories_ct IS NOT NULL"));
    }

    [Fact]
    public async Task A_sealed_grant_moved_to_another_agent_fails_closed()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        var store = Grants(db.DataSource);
        await store.GrantAsync("agent-1", "github", Grant("repo"), Guid.NewGuid(), Ct);
        await ExecAsync(db.DataSource, "UPDATE broker_agent_grant SET agent_id = 'agent-2'");

        await Assert.ThrowsAsync<ColumnSealException>(() => store.GetGrantAsync("agent-2", "github", Ct));
    }

    [Fact]
    public async Task A_grant_sealed_under_another_key_fails_closed()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        await Grants(db.DataSource).GrantAsync("agent-1", "github", Grant("repo"), Guid.NewGuid(), Ct);

        // A store holding a different key cannot open the row, and the read throws rather than granting.
        await Assert.ThrowsAsync<ColumnSealException>(() => Grants(db.DataSource, BrokerSeal.NewSealer()).GetGrantAsync("agent-1", "github", Ct));
    }

    [Fact]
    public async Task The_grant_table_refuses_a_row_with_both_forms_or_neither()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        const string head = "INSERT INTO broker_agent_grant (grant_id, agent_id, service, credential_kind, installation_id, permissions, granted_at, granted_approval, repositories, repositories_ct, repositories_nonce, repositories_key_id) " +
                            "VALUES (gen_random_uuid(), 'a', 's', 'appkey', 1, '{}'::jsonb, now(), gen_random_uuid(), ";

        await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(db.DataSource, head + "'[]'::jsonb, '\\x00', '\\x00', gen_random_uuid())"));
        await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(db.DataSource, head + "NULL, NULL, NULL, NULL)"));
    }

    [Fact]
    public async Task Old_plain_and_new_sealed_grants_read_together_and_the_backfill_seals_the_plain_ones()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        var store = Grants(db.DataSource);
        for (var i = 0; i < 5; i++)
        {
            await ExecAsync(db.DataSource,
                "INSERT INTO broker_agent_grant (grant_id, agent_id, service, credential_kind, installation_id, repositories, permissions, granted_at, granted_approval) " +
                "VALUES (gen_random_uuid(), $1, 'github', 'appkey', 1, $2::jsonb, '{\"contents\":\"read\"}'::jsonb, now(), gen_random_uuid())",
                "old-" + i, $"[\"{_repoCanary}{i}\"]");
        }

        await store.GrantAsync("new-agent", "github", Grant(_repoCanary + "new"), Guid.NewGuid(), Ct);

        Assert.Equal([_repoCanary + "2"], (await store.GetGrantAsync("old-2", "github", Ct))!.Repositories);
        Assert.Equal([_repoCanary + "new"], (await store.GetGrantAsync("new-agent", "github", Ct))!.Repositories);

        Assert.Equal(5, await ColumnBackfill.RunAsync(db.DataSource, BrokerSeal.Shared, PostgresAgentGrantStore.BackfillSpec, batchSize: 2, Ct));
        Assert.Equal(0, await ColumnBackfill.RunAsync(db.DataSource, BrokerSeal.Shared, PostgresAgentGrantStore.BackfillSpec, batchSize: 2, Ct));

        Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM broker_agent_grant WHERE repositories IS NOT NULL OR repositories_ct IS NULL"));
        for (var i = 0; i < 5; i++)
            Assert.Equal([_repoCanary + i], (await store.GetGrantAsync("old-" + i, "github", Ct))!.Repositories);
    }

    [Fact]
    public async Task The_storage_command_seals_both_tables_through_the_contributed_specs()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        await ExecAsync(db.DataSource,
            "INSERT INTO broker_rotation_candidate (secret_class, candidate_id, state, detail, created_at, updated_at) VALUES ('secret-scope-key', 'old', 'staged', $1, now(), now())", _noteCanary);
        await ExecAsync(db.DataSource,
            "INSERT INTO broker_agent_grant (grant_id, agent_id, service, credential_kind, installation_id, repositories, permissions, granted_at, granted_approval) " +
            "VALUES (gen_random_uuid(), 'old-agent', 'github', 'appkey', 1, $1::jsonb, '{}'::jsonb, now(), gen_random_uuid())", $"[\"{_repoCanary}\"]");
        using var services = new SealBackfillServices(db.DataSource, BrokerSeal.Shared, new RecordingAudit(), new ColumnBackfillRegistry([new BrokerGrantColumnBackfill()]));
        Assert.Equal(["broker_agent_grant", "broker_rotation_candidate"], services.Registry.Names);

        foreach (var table in new[] { "broker_agent_grant", "broker_rotation_candidate" })
        {
            var writer = new StringWriter();
            var exit = await SealBackfillCommand.RunAsync(["--table", table, "--maintenance", "--confirm-backup"], writer, services, Ct);
            Assert.True(exit == 0, writer.ToString());
        }

        Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM broker_agent_grant WHERE repositories IS NOT NULL OR repositories_ct IS NULL"));
        Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM broker_rotation_candidate WHERE detail IS NOT NULL OR detail_ct IS NULL"));
        Assert.Equal([_repoCanary], (await Grants(db.DataSource).GetGrantAsync("old-agent", "github", Ct))!.Repositories);
        Assert.Equal(_noteCanary, Assert.Single(await Log(db.DataSource).ListOpenAsync("secret-scope-key", Ct)).Detail);
    }
}
