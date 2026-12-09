using System.Collections.Immutable;
using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Approvals.Db;
using Bazaar.Server.Security.Taint;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Tests.Security.Approvals.Db;

/// <summary>approval.payload and approval.target are sealed (doc 63 section 9, class A): stored as ciphertext, read back as text, and old plain rows are sealed by the resumable backfill.</summary>
public sealed class ApprovalSealTests
{
    private const string _payloadCanary = "CANARY-approval-payload-4417";
    private const string _targetCanary = "CANARY-approval-target-9082";

    private static readonly DateTimeOffset _t0 = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    private static readonly string[] _migrations = ["0011_approval.sql", "approval/0001_approval_seal.sql"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private static ApprovalRequest Pending(Guid id, string agent, string? target) => new(
        Id: id,
        AgentId: agent,
        SessionId: Guid.NewGuid(),
        Tool: "github.merge",
        Target: target,
        ArgsHash: new byte[32],
        PayloadJson: "{\"note\":\"" + _payloadCanary + "\"}",
        TaintSources: ImmutableArray<TaintSource>.Empty,
        Status: ApprovalStatus.Pending,
        RequestedAt: _t0,
        ExpiresAt: _t0.AddHours(24));

    /// <summary>A database with only the approval table and its seal migration (the full chain needs uuidv7, which older PostgreSQL lacks).</summary>
    private static async Task<PgTestDatabase> CreateDbAsync()
    {
        SkipWithoutDatabase();
        return await PgTestDatabase.CreateAsync("approval_seal", async (ds, token) =>
        {
            var assembly = typeof(Bazaar.Server.Sql.SqlAssembly).Assembly;
            foreach (var file in _migrations)
            {
                var suffix = file.Replace('/', '.');
                var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith(suffix, StringComparison.Ordinal));
                using var stream = assembly.GetManifestResourceStream(name)!;
                var sql = await new StreamReader(stream).ReadToEndAsync(token);
                // The runtime role is not part of this check.
                var kept = string.Join('\n', sql.Split('\n').Where(l => !l.StartsWith("REVOKE", StringComparison.Ordinal) && !l.StartsWith("GRANT", StringComparison.Ordinal)));
                await using var cmd = ds.CreateCommand(kept);
                await cmd.ExecuteNonQueryAsync(token);
            }
        }, Ct);
    }

    private static async Task<object?> ScalarAsync(NpgsqlDataSource ds, string sql)
    {
        await using var cmd = ds.CreateCommand(sql);
        return await cmd.ExecuteScalarAsync(Ct);
    }

    [Fact]
    public async Task A_new_row_stores_ciphertext_with_no_canary_and_reads_back_as_text()
    {
        await using var db = await CreateDbAsync();
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var id = Guid.NewGuid();
        await store.InsertAsync(Pending(id, "agent:a", _targetCanary), Ct);

        await using (var cmd = db.DataSource.CreateCommand("SELECT payload, target, payload_ct, payload_nonce, payload_key_id, target_ct, target_nonce, target_key_id FROM approval"))
        await using (var reader = await cmd.ExecuteReaderAsync(Ct))
        {
            Assert.True(await reader.ReadAsync(Ct));
            Assert.True(reader.IsDBNull(0));
            Assert.True(reader.IsDBNull(1));
            Assert.DoesNotContain(_payloadCanary, Encoding.Latin1.GetString(reader.GetFieldValue<byte[]>(2)), StringComparison.Ordinal);
            Assert.DoesNotContain(_targetCanary, Encoding.Latin1.GetString(reader.GetFieldValue<byte[]>(5)), StringComparison.Ordinal);
            foreach (var i in new[] { 3, 4, 6, 7 })
                Assert.False(reader.IsDBNull(i));
        }

        var row = await store.GetAsync(id, Ct);
        Assert.NotNull(row);
        Assert.Equal(_targetCanary, row.Target);
        Assert.Contains(_payloadCanary, row.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_row_with_no_target_has_no_target_ciphertext_and_a_sealed_update_still_round_trips()
    {
        await using var db = await CreateDbAsync();
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var id = Guid.NewGuid();
        var pending = Pending(id, "agent:a", target: null);
        await store.InsertAsync(pending, Ct);
        Assert.Equal(true, await ScalarAsync(db.DataSource, "SELECT target_ct IS NULL AND target IS NULL FROM approval"));

        var approved = pending with { Status = ApprovalStatus.Approved, DecidedBy = "owner", DeviceId = "d", DecidedAt = _t0.AddMinutes(1), Signature = new byte[64] };
        Assert.True(await store.TryReplaceAsync(id, ApprovalStatus.Pending, approved, Ct));

        Assert.Equal(true, await ScalarAsync(db.DataSource, "SELECT payload IS NULL AND payload_ct IS NOT NULL FROM approval"));
        var row = await store.GetAsync(id, Ct);
        Assert.Equal(ApprovalStatus.Approved, row!.Status);
        Assert.Null(row.Target);
        Assert.Contains(_payloadCanary, row.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sealed_row_moved_to_another_agent_fails_closed()
    {
        await using var db = await CreateDbAsync();
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var id = Guid.NewGuid();
        await store.InsertAsync(Pending(id, "agent:a", _targetCanary), Ct);
        await using (var cmd = db.DataSource.CreateCommand("UPDATE approval SET agent_id = 'agent:b'"))
            await cmd.ExecuteNonQueryAsync(Ct);

        await Assert.ThrowsAsync<ColumnSealException>(() => store.GetAsync(id, Ct));
    }

    [Fact]
    public async Task A_sealed_payload_moved_to_another_row_fails_closed()
    {
        await using var db = await CreateDbAsync();
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await store.InsertAsync(Pending(first, "agent:a", null), Ct);
        await store.InsertAsync(Pending(second, "agent:a", null), Ct);
        await using (var cmd = db.DataSource.CreateCommand(
            "UPDATE approval SET payload_ct = (SELECT payload_ct FROM approval WHERE id = @a), payload_nonce = (SELECT payload_nonce FROM approval WHERE id = @a), " +
            "payload_key_id = (SELECT payload_key_id FROM approval WHERE id = @a) WHERE id = @b"))
        {
            cmd.Parameters.AddWithValue("a", first);
            cmd.Parameters.AddWithValue("b", second);
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        await Assert.ThrowsAsync<ColumnSealException>(() => store.GetAsync(second, Ct));
    }

    [Fact]
    public async Task A_row_may_not_hold_both_forms()
    {
        await using var db = await CreateDbAsync();
        await new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer()).InsertAsync(Pending(Guid.NewGuid(), "agent:a", null), Ct);

        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var cmd = db.DataSource.CreateCommand("UPDATE approval SET payload = '{}'::jsonb");
            await cmd.ExecuteNonQueryAsync(Ct);
        });
        Assert.Equal("23514", ex.SqlState);
    }

    [Fact]
    public async Task A_read_only_store_without_a_key_shows_markers_for_sealed_values_and_cannot_write()
    {
        await using var db = await CreateDbAsync();
        var id = Guid.NewGuid();
        await new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer()).InsertAsync(Pending(id, "agent:a", _targetCanary), Ct);

        var readOnly = new PostgresApprovalStore(db.DataSource, sealer: null);
        var row = await readOnly.GetAsync(id, Ct);
        Assert.Equal(PostgresApprovalStore.SealedTargetMarker, row!.Target);
        Assert.DoesNotContain(_payloadCanary, row.PayloadJson, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => readOnly.InsertAsync(Pending(Guid.NewGuid(), "agent:a", null), Ct));
    }

    [Fact]
    public async Task The_backfill_seals_old_plain_rows_resumes_and_a_second_run_does_nothing_and_mixed_rows_read()
    {
        await using var db = await CreateDbAsync();
        var sealer = ApprovalTestDb.NewSealer();
        var store = new PostgresApprovalStore(db.DataSource, sealer);

        var plainIds = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var id = Guid.NewGuid();
            plainIds.Add(id);
            await using var cmd = db.DataSource.CreateCommand(
                "INSERT INTO approval (id, agent_id, session_id, tool, target, args_hash, payload, status, requested_at, expires_at) " +
                "VALUES (@id, 'agent:a', @s, 'github.merge', @t, @h, CAST(@p AS jsonb), 'pending', now(), now() + interval '1 day')");
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("s", Guid.NewGuid());
            // Two rows have no target, to prove the target backfill skips them.
            cmd.Parameters.AddWithValue("t", i < 2 ? DBNull.Value : _targetCanary + i);
            cmd.Parameters.AddWithValue("h", new byte[32]);
            cmd.Parameters.AddWithValue("p", "{\"n\":" + i + "}");
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        // A sealed row beside the plain ones: the table is mixed until the backfill has run.
        var sealedId = Guid.NewGuid();
        await store.InsertAsync(Pending(sealedId, "agent:a", _targetCanary), Ct);
        var mixed = await store.GetAsync(plainIds[4], Ct);
        Assert.Equal(_targetCanary + 4, mixed!.Target);
        Assert.Equal("{\"n\": 4}", mixed.PayloadJson);

        Assert.Equal(5, await ColumnBackfill.RunAsync(db.DataSource, sealer, PostgresApprovalStore.PayloadBackfillSpec, batchSize: 2, Ct));
        Assert.Equal(0, await ColumnBackfill.RunAsync(db.DataSource, sealer, PostgresApprovalStore.PayloadBackfillSpec, batchSize: 2, Ct));
        Assert.Equal(3, await ColumnBackfill.RunAsync(db.DataSource, sealer, PostgresApprovalStore.TargetBackfillSpec, batchSize: 2, Ct));
        Assert.Equal(0, await ColumnBackfill.RunAsync(db.DataSource, sealer, PostgresApprovalStore.TargetBackfillSpec, batchSize: 2, Ct));

        Assert.Equal(0L, await ScalarAsync(db.DataSource, "SELECT count(*) FROM approval WHERE payload IS NOT NULL OR target IS NOT NULL OR payload_ct IS NULL"));
        for (var i = 0; i < 5; i++)
        {
            var row = await store.GetAsync(plainIds[i], Ct);
            Assert.Equal("{\"n\": " + i + "}", row!.PayloadJson);
            Assert.Equal(i < 2 ? null : _targetCanary + i, row.Target);
        }
    }
}
