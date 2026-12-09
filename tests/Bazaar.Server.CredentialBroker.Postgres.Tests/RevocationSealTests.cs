using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Backfill;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Identity;
using Bazaar.Server.Security.Audit;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Postgres.Tests;

/// <summary>
/// <c>broker_revocation.reason</c> is sealed (doc 63 section 9, class A): the stored bytes hold no plain reason, it round trips, a moved value fails closed,
/// plain rows from before the migration stay readable, and <c>storage seal-backfill</c> seals them in append-only mode (the table has a row trigger).
/// </summary>
public sealed class RevocationSealTests
{
    private const string _canary = "CANARY-broker-reason-7742";
    private const string _skipReason = "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class SealAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private static async Task<long> CountAsync(NpgsqlDataSource ds, string sql)
    {
        await using var cmd = ds.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private static async Task InsertPlainAsync(NpgsqlDataSource ds, string kind, Guid subject, string reason)
    {
        await using var cmd = ds.CreateCommand("INSERT INTO broker_revocation (kind, subject_id, revoked_at, reason) VALUES ($1, $2, now(), $3)");
        cmd.Parameters.AddWithValue(kind);
        cmd.Parameters.AddWithValue(subject);
        cmd.Parameters.AddWithValue(reason);
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task A_new_revocation_stores_the_reason_as_ciphertext_and_reads_back()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        var store = new PostgresBrokerRevocationStore(db.DataSource, new TestSealer());
        var lease = new LeaseId(Guid.NewGuid());
        var secret = new CredentialId(Guid.NewGuid());

        await store.RevokeLeaseAsync(lease, Ct);
        await store.RevokeSecretAsync(secret, Ct);

        Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM broker_revocation WHERE reason IS NOT NULL"));
        Assert.Equal(2L, await CountAsync(db.DataSource, "SELECT count(*) FROM broker_revocation WHERE reason_ct IS NOT NULL AND reason_nonce IS NOT NULL AND reason_key_id IS NOT NULL"));
        await using (var raw = db.DataSource.CreateCommand("SELECT reason_ct FROM broker_revocation"))
        await using (var reader = await raw.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
                Assert.DoesNotContain("credential broker", Encoding.Latin1.GetString(reader.GetFieldValue<byte[]>(0)), StringComparison.Ordinal);
        }

        Assert.Equal("revoked through the credential broker", await store.ReadReasonAsync("lease", lease.Value, Ct));
        Assert.Equal("revoked through the credential broker", await store.ReadReasonAsync("secret", secret.Value, Ct));
        Assert.Null(await store.ReadReasonAsync("lease", Guid.NewGuid(), Ct));
        // The lookups never read the reason.
        Assert.True(await store.IsLeaseRevokedAsync(lease, Ct));
        Assert.True(await store.IsSecretRevokedAsync(secret, Ct));
    }

    [Fact]
    public async Task A_reason_moved_to_another_row_fails_closed()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        var store = new PostgresBrokerRevocationStore(db.DataSource, new TestSealer());
        var lease = new LeaseId(Guid.NewGuid());
        var other = Guid.NewGuid();
        await store.RevokeLeaseAsync(lease, Ct);

        await using (var move = db.DataSource.CreateCommand(
            "INSERT INTO broker_revocation (kind, subject_id, revoked_at, reason_ct, reason_nonce, reason_key_id) SELECT kind, $1, revoked_at, reason_ct, reason_nonce, reason_key_id FROM broker_revocation"))
        {
            move.Parameters.AddWithValue(other);
            await move.ExecuteNonQueryAsync(Ct);
        }

        await Assert.ThrowsAsync<ColumnSealException>(() => store.ReadReasonAsync("lease", other, Ct));
        Assert.Equal("revoked through the credential broker", await store.ReadReasonAsync("lease", lease.Value, Ct));
    }

    [Fact]
    public async Task A_row_may_not_hold_both_forms_or_neither()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        await new PostgresBrokerRevocationStore(db.DataSource, new TestSealer()).RevokeLeaseAsync(new LeaseId(Guid.NewGuid()), Ct);

        await using var neither = db.DataSource.CreateCommand("INSERT INTO broker_revocation (kind, subject_id, revoked_at) VALUES ('lease', gen_random_uuid(), now())");
        await Assert.ThrowsAsync<PostgresException>(() => neither.ExecuteNonQueryAsync(Ct));
        await using var both = db.DataSource.CreateCommand(
            "INSERT INTO broker_revocation (kind, subject_id, revoked_at, reason, reason_ct, reason_nonce, reason_key_id) SELECT 'secret', gen_random_uuid(), now(), 'x', reason_ct, reason_nonce, reason_key_id FROM broker_revocation");
        await Assert.ThrowsAsync<PostgresException>(() => both.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task Plain_rows_from_before_the_migration_are_read_beside_sealed_ones()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        var store = new PostgresBrokerRevocationStore(db.DataSource, new TestSealer());
        var old = Guid.NewGuid();
        var fresh = new LeaseId(Guid.NewGuid());
        await InsertPlainAsync(db.DataSource, "lease", old, _canary);
        await store.RevokeLeaseAsync(fresh, Ct);

        Assert.Equal(_canary, await store.ReadReasonAsync("lease", old, Ct));
        Assert.Equal("revoked through the credential broker", await store.ReadReasonAsync("lease", fresh.Value, Ct));
        Assert.True(await store.IsLeaseRevokedAsync(new LeaseId(old), Ct));
    }

    [Fact]
    public async Task The_seal_backfill_command_seals_the_old_rows_in_append_only_mode()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await BrokerDatabase.CreateAsync(Ct);
        var sealer = new TestSealer();
        var store = new PostgresBrokerRevocationStore(db.DataSource, sealer);
        var plain = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        for (var i = 0; i < plain.Length; i++)
            await InsertPlainAsync(db.DataSource, i % 2 == 0 ? "lease" : "secret", plain[i], _canary + i);
        var fresh = new LeaseId(Guid.NewGuid());
        await store.RevokeLeaseAsync(fresh, Ct);

        // The runtime path cannot change a row, and neither can the owner role while the trigger is enabled.
        await using (var update = db.DataSource.CreateCommand("UPDATE broker_revocation SET reason = NULL"))
            await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync(Ct));

        const string others = "SELECT coalesce(md5(string_agg(row(revocation_id, kind, subject_id, revoked_at)::text, '|' ORDER BY revocation_id)), '') FROM broker_revocation";
        await using var beforeCmd = db.DataSource.CreateCommand(others);
        var before = (string)(await beforeCmd.ExecuteScalarAsync(Ct))!;
        var audit = new SealAudit();
        using var services = new SealBackfillServices(db.DataSource, sealer, audit, new ColumnBackfillRegistry([new CredentialBrokerColumnBackfill()]));

        var run = await RunAsync(services, "--table broker_revocation --batch 2 --maintenance --confirm-backup");

        Assert.Equal(0, run.Exit);
        Assert.Contains("trigger check: enabled (broker_revocation_append_only)", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(_canary, run.Output + string.Concat(audit.Entries.Select(e => e.Payload)), StringComparison.Ordinal);
        Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM broker_revocation WHERE reason IS NOT NULL"));
        Assert.Equal(6L, await CountAsync(db.DataSource, "SELECT count(*) FROM broker_revocation WHERE reason_ct IS NOT NULL"));
        Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM pg_trigger WHERE tgname = 'broker_revocation_append_only' AND NOT tgisinternal AND tgenabled <> 'O'"));
        await using var afterCmd = db.DataSource.CreateCommand(others);
        Assert.Equal(before, (string)(await afterCmd.ExecuteScalarAsync(Ct))!);

        for (var i = 0; i < plain.Length; i++)
            Assert.Equal(_canary + i, await store.ReadReasonAsync(i % 2 == 0 ? "lease" : "secret", plain[i], Ct));

        // The guard is back: a runtime-style UPDATE and a DELETE are still refused.
        await using (var update = db.DataSource.CreateCommand("UPDATE broker_revocation SET revoked_at = now()"))
            await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync(Ct));
        await using (var delete = db.DataSource.CreateCommand("DELETE FROM broker_revocation"))
            await Assert.ThrowsAsync<PostgresException>(() => delete.ExecuteNonQueryAsync(Ct));

        var again = await RunAsync(services, "--table broker_revocation --maintenance --confirm-backup");
        Assert.Equal(0, again.Exit);
    }

    [Fact]
    public void The_table_is_on_the_allowlist_with_its_row_trigger_only()
    {
        var entry = AppendOnlyBackfillAllowlist.Find("broker_revocation");
        Assert.NotNull(entry);
        Assert.Equal(["broker_revocation_append_only"], entry.Triggers);
        Assert.Equal(["kind", "subject_id"], PostgresBrokerRevocationStore.BackfillSpec.KeyColumns);
        var id = Guid.NewGuid();
        Assert.Equal(new ColumnSealContext("broker_revocation", "reason", "lease:" + id.ToString("D"), "credential_broker"), PostgresBrokerRevocationStore.ReasonContext("lease", id));
    }

    private static async Task<(int Exit, string Output)> RunAsync(SealBackfillServices services, string args)
    {
        var writer = new StringWriter();
        var exit = await SealBackfillCommand.RunAsync(args.Split(' ', StringSplitOptions.RemoveEmptyEntries), writer, services, Ct);
        return (exit, writer.ToString());
    }
}
