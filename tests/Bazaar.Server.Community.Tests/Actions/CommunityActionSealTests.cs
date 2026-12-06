using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Community.Actions;
using Bazaar.Server.Identity.Kek;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Community.Tests.Actions;

/// <summary>community_action.body is sealed (doc 63 section 9, class A): stored as ciphertext, read back as text, and old plain rows are sealed by the resumable backfill.</summary>
public sealed class CommunityActionSealTests
{
    private const string _canary = "CANARY-community-body-7731";
    private static readonly string[] _migrations = ["0003_community_action.sql", "0007_community_action_seal.sql"];

    private static async Task<PgTestDatabase> CreateDbAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("community_seal", async (ds, token) =>
        {
            var assembly = typeof(Bazaar.Server.Sql.SqlAssembly).Assembly;
            foreach (var file in _migrations)
            {
                var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith(file, StringComparison.Ordinal));
                using var stream = assembly.GetManifestResourceStream(name)!;
                var sql = await new StreamReader(stream).ReadToEndAsync(token);
                // The runtime role is not part of this check.
                var kept = string.Join('\n', sql.Split('\n').Where(l => !l.StartsWith("REVOKE", StringComparison.Ordinal) && !l.StartsWith("GRANT", StringComparison.Ordinal)));
                await using var cmd = ds.CreateCommand(kept);
                await cmd.ExecuteNonQueryAsync(token);
            }
        }, ct);
    }

    private static ColumnSealer NewSealer() =>
        new ColumnSealer(new InMemoryColumnDekStore(FileKekProvider.Open(Path.Combine(Path.GetTempPath(), "community-seal-" + Guid.NewGuid().ToString("N"), "kek.bin"))));

    private static CommunityActionRecord Record(string agent, string body) =>
        new(0, agent, "sponsor", "github", CommunityAction.NewPost, null, body, System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(body)), null, "[]", null, "done", DateTimeOffset.UtcNow);

    [Fact]
    public async Task A_new_body_is_stored_as_ciphertext_and_read_back_as_text()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await CreateDbAsync(ct);
        var sql = new NpgsqlCommunityActionSql(db.DataSource, NewSealer());

        await sql.InsertAsync(Record("agent-a", _canary), ct);

        await using (var cmd = db.DataSource.CreateCommand("SELECT body, body_ct, body_nonce, body_key_id FROM community_action"))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            Assert.True(reader.IsDBNull(0));
            Assert.DoesNotContain(_canary, Encoding.Latin1.GetString(reader.GetFieldValue<byte[]>(1)), StringComparison.Ordinal);
            Assert.False(reader.IsDBNull(2));
            Assert.False(reader.IsDBNull(3));
        }

        var rows = await sql.ListForAgentAsync("agent-a", "github", 10, ct);
        Assert.Equal(_canary, Assert.Single(rows).Body);
    }

    [Fact]
    public async Task A_sealed_body_moved_to_another_agent_fails_closed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await CreateDbAsync(ct);
        var sealer = NewSealer();
        var sql = new NpgsqlCommunityActionSql(db.DataSource, sealer);
        await sql.InsertAsync(Record("agent-a", _canary), ct);
        await using (var cmd = db.DataSource.CreateCommand("UPDATE community_action SET agent_id = 'agent-b'"))
            await cmd.ExecuteNonQueryAsync(ct);

        await Assert.ThrowsAsync<ColumnSealException>(() => sql.ListForAgentAsync("agent-b", "github", 10, ct));
    }

    [Fact]
    public async Task The_backfill_seals_rows_written_before_the_migration_and_a_second_run_does_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await CreateDbAsync(ct);
        var sealer = NewSealer();
        for (var i = 0; i < 5; i++)
        {
            await using var cmd = db.DataSource.CreateCommand(
                "INSERT INTO community_action (agent_id, sponsor_id, platform, action, body, body_sha256, status) VALUES ('agent-a', 's', 'github', 'NewPost', $1, sha256(convert_to($1, 'UTF8')), 'done')");
            cmd.Parameters.AddWithValue(_canary + i);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        Assert.Equal(5, await ColumnBackfill.RunAsync(db.DataSource, sealer, NpgsqlCommunityActionSql.BackfillSpec, batchSize: 2, ct));
        Assert.Equal(0, await ColumnBackfill.RunAsync(db.DataSource, sealer, NpgsqlCommunityActionSql.BackfillSpec, batchSize: 2, ct));

        await using (var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM community_action WHERE body IS NOT NULL OR body_ct IS NULL"))
            Assert.Equal(0L, await cmd.ExecuteScalarAsync(ct));

        var rows = await new NpgsqlCommunityActionSql(db.DataSource, sealer).ListForAgentAsync("agent-a", "github", 10, ct);
        Assert.Equal(Enumerable.Range(0, 5).Select(i => _canary + i).Order(), rows.Select(r => r.Body!).Order());
    }
}
