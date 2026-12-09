using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Db;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Tests.Security.Audit.Db;

/// <summary>
/// Rows of kind <c>seal.anchor.*</c> are retention exempt in the database itself (audit/0005; doc 61 "Audit-log anchor"). A future pruner
/// has to relax the append-only guard of common/0004 to delete anything, and these tests show that even then an anchor row stays.
/// </summary>
public sealed class AuditRetentionGuardTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task ExecAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> CountAsync(NpgsqlDataSource source, string where)
    {
        await using var command = source.CreateCommand($"SELECT count(*) FROM audit_log WHERE {where}");
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task Both_guard_triggers_exist_and_are_enabled()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var db = await AuditTestDb.CreateAsync(Ct);

        await using var command = db.DataSource.CreateCommand(
            "SELECT tgname FROM pg_trigger WHERE tgrelid = 'audit_log'::regclass AND tgenabled = 'O' AND tgname LIKE 'audit_log_keep_seal_anchor%' ORDER BY tgname");
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
            names.Add(reader.GetString(0));

        Assert.Equal(["audit_log_keep_seal_anchor", "audit_log_keep_seal_anchor_truncate"], names);
    }

    [Fact]
    public async Task A_pruner_that_relaxes_the_append_only_guard_still_cannot_remove_change_or_truncate_an_anchor_row()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var db = await AuditTestDb.CreateAsync(Ct);
        var log = new PostgresAuditLog(db.DataSource);
        await log.AppendAsync(new AuditEntry(_t0, "agent:x", "tool.call", "{\"n\":1}"), Ct);
        await log.AppendAsync(new AuditEntry(_t0.AddSeconds(1), "system:sealed-storage", "seal.anchor.publish", "{\"scope\":\"soul:1\",\"generation\":1,\"manifestHash\":\"aa\"}"), Ct);
        await log.AppendAsync(new AuditEntry(_t0.AddSeconds(2), "system:sealed-storage", "seal.anchor.clear", "{\"scope\":\"soul:1\"}"), Ct);

        // What a retention job would have to do first: relax the append-only guards (the deliberate DDL step of common/0004).
        await ExecAsync(db.DataSource, "ALTER TABLE audit_log DISABLE TRIGGER audit_log_no_update_or_delete");
        await ExecAsync(db.DataSource, "ALTER TABLE audit_log DISABLE TRIGGER audit_log_no_truncate");

        // An ordinary row is now prunable (the pruner works) ...
        await ExecAsync(db.DataSource, "DELETE FROM audit_log WHERE kind = 'tool.call'");
        Assert.Equal(0, await CountAsync(db.DataSource, "kind = 'tool.call'"));

        // ... and an anchor row is not, by DELETE, UPDATE or TRUNCATE.
        foreach (var statement in new[]
        {
            "DELETE FROM audit_log WHERE kind LIKE 'seal.anchor.%'",
            "DELETE FROM audit_log",
            "UPDATE audit_log SET actor = 'x' WHERE kind = 'seal.anchor.publish'",
            "TRUNCATE audit_log",
        })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(db.DataSource, statement));
            Assert.Equal("42501", ex.SqlState);
            Assert.Contains("retention exempt", ex.MessageText, StringComparison.Ordinal);
        }

        Assert.Equal(2, await CountAsync(db.DataSource, "kind LIKE 'seal.anchor.%'"));
    }
}
