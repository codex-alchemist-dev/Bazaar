using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Backfill;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.Security.Audit;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.OwnerRecovery.Postgres.Tests;

/// <summary>
/// <c>owner_recovery_event.payload</c> is sealed (doc 63 section 9, class A): the canary is not in the stored bytes, the payload round trips, a moved value
/// fails closed, plain rows from before the migration stay readable beside sealed ones, and <c>storage seal-backfill</c> seals the old rows.
/// </summary>
public sealed class EventSealTests
{
    private const string _canary = "CANARY-recovery-event-5521";
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly byte[] _nonce = new byte[32];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private static RecoveryCase NewCase(string id) =>
        RecoveryCase.Initiate(id, QuorumPolicy.Default, "m1", ["dev1"], ["m1", "m2", "m3"], _now).Case;

    private static string Payload(int n) => $"{{\"note\":\"{_canary}-{n}\"}}";

    private static async Task InsertPlainEventAsync(NpgsqlDataSource ds, string caseId, int seq, string kind, string payload)
    {
        await using var cmd = ds.CreateCommand("INSERT INTO owner_recovery_event (case_id, seq, kind, payload) VALUES ($1, $2, $3, $4)");
        cmd.Parameters.AddWithValue(caseId);
        cmd.Parameters.AddWithValue(seq);
        cmd.Parameters.AddWithValue(kind);
        cmd.Parameters.AddWithValue(payload);
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> CountAsync(NpgsqlDataSource ds, string sql)
    {
        await using var cmd = ds.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task A_new_event_is_stored_as_ciphertext_and_round_trips()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        await using var db = await RecoveryDb.CreateAsync(Ct);
        var store = new PostgresRecoveryCaseStore(db.DataSource, new TestSealer());
        Assert.True(await store.TryInsertAsync(NewCase("a"), [new("recovery.test", Payload(1)), new("recovery.test2", Payload(2))], _nonce, Ct));

        Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM owner_recovery_event WHERE payload IS NOT NULL"));
        Assert.Equal(2L, await CountAsync(db.DataSource, "SELECT count(*) FROM owner_recovery_event WHERE payload_ct IS NOT NULL AND payload_nonce IS NOT NULL AND payload_key_id IS NOT NULL"));
        await using (var raw = db.DataSource.CreateCommand("SELECT payload_ct FROM owner_recovery_event"))
        await using (var reader = await raw.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
                Assert.DoesNotContain(_canary, Encoding.Latin1.GetString(reader.GetFieldValue<byte[]>(0)), StringComparison.Ordinal);
        }

        // The whole row, as text, has no canary either.
        Assert.Equal(0L, await CountAsync(db.DataSource, $"SELECT count(*) FROM owner_recovery_event e WHERE e::text LIKE '%{_canary}%'"));

        var events = await store.ReadEventsAsync("a", Ct);
        Assert.Equal([("recovery.test", Payload(1)), ("recovery.test2", Payload(2))], events.Select(e => (e.Kind, e.Payload)));
    }

    [Fact]
    public async Task A_payload_moved_to_another_row_fails_closed()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        await using var db = await RecoveryDb.CreateAsync(Ct);
        var store = new PostgresRecoveryCaseStore(db.DataSource, new TestSealer());
        await store.TryInsertAsync(NewCase("a"), [new("recovery.test", Payload(1))], _nonce, Ct);

        // Copy the sealed value of (a, 1) to (a, 2): same bytes, other row key.
        await using (var move = db.DataSource.CreateCommand(
            "INSERT INTO owner_recovery_event (case_id, seq, kind, payload_ct, payload_nonce, payload_key_id) SELECT case_id, 2, kind, payload_ct, payload_nonce, payload_key_id FROM owner_recovery_event WHERE seq = 1"))
        {
            await move.ExecuteNonQueryAsync(Ct);
        }

        await Assert.ThrowsAsync<ColumnSealException>(() => store.ReadEventsAsync("a", Ct));
    }

    [Fact]
    public async Task A_row_may_not_hold_both_forms_or_neither()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        await using var db = await RecoveryDb.CreateAsync(Ct);
        var store = new PostgresRecoveryCaseStore(db.DataSource, new TestSealer());
        await store.TryInsertAsync(NewCase("a"), [new("recovery.test", Payload(1))], _nonce, Ct);

        await using var both = db.DataSource.CreateCommand("UPDATE owner_recovery_event SET payload = 'x' WHERE seq = 1");
        await Assert.ThrowsAsync<PostgresException>(() => both.ExecuteNonQueryAsync(Ct));
        await using var neither = db.DataSource.CreateCommand("INSERT INTO owner_recovery_event (case_id, seq, kind) VALUES ('a', 9, 'x')");
        await Assert.ThrowsAsync<PostgresException>(() => neither.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task Plain_rows_from_before_the_migration_are_read_beside_sealed_ones()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        await using var db = await RecoveryDb.CreateAsync(Ct);
        var store = new PostgresRecoveryCaseStore(db.DataSource, new TestSealer());
        var created = NewCase("a");
        await store.TryInsertAsync(created, [], _nonce, Ct);
        await InsertPlainEventAsync(db.DataSource, "a", 1, "old", Payload(1));
        var next = created.StartTimeLock(_now);
        await store.TryUpdateAsync(next.Case, 1, [new("new", Payload(2))], Ct);

        var events = await store.ReadEventsAsync("a", Ct);

        Assert.Equal([("old", Payload(1)), ("new", Payload(2))], events.Select(e => (e.Kind, e.Payload)));
        Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM owner_recovery_event WHERE payload IS NOT NULL"));
        Assert.Equal(1L, await CountAsync(db.DataSource, "SELECT count(*) FROM owner_recovery_event WHERE payload_ct IS NOT NULL"));
    }

    [Fact]
    public async Task The_seal_backfill_command_seals_the_old_rows_without_touching_other_columns()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        await using var db = await RecoveryDb.CreateAsync(Ct);
        var sealer = new TestSealer();
        var store = new PostgresRecoveryCaseStore(db.DataSource, sealer);
        await store.TryInsertAsync(NewCase("a"), [new("sealed", Payload(0))], _nonce, Ct);
        for (var i = 2; i <= 6; i++)
            await InsertPlainEventAsync(db.DataSource, "a", i, "old" + i, Payload(i));

        const string others = "SELECT coalesce(md5(string_agg(row(case_id, seq, kind, at)::text, '|' ORDER BY case_id, seq)), '') FROM owner_recovery_event";
        await using var beforeCmd = db.DataSource.CreateCommand(others);
        var before = (string)(await beforeCmd.ExecuteScalarAsync(Ct))!;
        var audit = new RecordingAudit();
        using var services = new SealBackfillServices(db.DataSource, sealer, audit, new ColumnBackfillRegistry([new OwnerRecoveryColumnBackfill()]));

        var run = await RunAsync(services, "--table owner_recovery_event --batch 2 --maintenance --confirm-backup");

        Assert.Equal(0, run.Exit);
        Assert.Contains("owner_recovery_event", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("trigger", run.Output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_canary, run.Output + string.Concat(audit.Entries.Select(e => e.Payload)), StringComparison.Ordinal);
        Assert.Equal(0L, await CountAsync(db.DataSource, "SELECT count(*) FROM owner_recovery_event WHERE payload IS NOT NULL"));
        Assert.Equal(6L, await CountAsync(db.DataSource, "SELECT count(*) FROM owner_recovery_event WHERE payload_ct IS NOT NULL"));
        await using var afterCmd = db.DataSource.CreateCommand(others);
        Assert.Equal(before, (string)(await afterCmd.ExecuteScalarAsync(Ct))!);

        var events = await store.ReadEventsAsync("a", Ct);
        Assert.Equal(6, events.Count);
        Assert.Equal(Payload(0), events[0].Payload);
        Assert.Equal(Payload(4), events.Single(e => e.Kind == "old4").Payload);

        // A second run finds nothing left.
        var again = await RunAsync(services, "--table owner_recovery_event --maintenance --confirm-backup");
        Assert.Equal(0, again.Exit);
        Assert.Equal(6L, await CountAsync(db.DataSource, "SELECT count(*) FROM owner_recovery_event WHERE payload_ct IS NOT NULL"));
    }

    [Fact]
    public void The_table_is_append_only_by_privilege_so_it_is_not_on_the_trigger_allowlist()
    {
        Assert.Null(AppendOnlyBackfillAllowlist.Find("owner_recovery_event"));
        Assert.Equal(["case_id", "seq"], PostgresRecoveryCaseStore.PayloadBackfillSpec.KeyColumns);
        Assert.Equal(new ColumnSealContext("owner_recovery_event", "payload", "a:3", "owner_recovery"), PostgresRecoveryCaseStore.PayloadContext("a", 3));
    }

    private static async Task<(int Exit, string Output)> RunAsync(SealBackfillServices services, string args)
    {
        var writer = new StringWriter();
        var exit = await SealBackfillCommand.RunAsync(args.Split(' ', StringSplitOptions.RemoveEmptyEntries), writer, services, Ct);
        return (exit, writer.ToString());
    }
}
