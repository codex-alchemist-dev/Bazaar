using System.Data.Common;
using System.Text.Json;
using Bazaar.OfflineSync;
using Bazaar.Server.Security.Audit;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.OfflineSync.Postgres.Tests;

/// <summary>Each merge outcome appends one Tabula audit entry on the write's transaction (doc 48 section 5.5a, doc 56 section 9).</summary>
public sealed class OfflineSyncTabulaAuditTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Chain(bool fail = false) : ITransactionalAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public List<DbTransaction> Transactions { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => throw new InvalidOperationException("must use the write's transaction");

        public Task AppendInTransactionAsync(DbConnection conn, DbTransaction tx, AuditEntry e, CancellationToken ct = default)
        {
            if (fail)
            {
                throw new InvalidOperationException("chain down");
            }

            Entries.Add(e);
            Transactions.Add(tx);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task An_applied_write_appends_one_chain_entry_carrying_the_row_digest()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        await using var db = await OfflineSyncDb.CreateAsync(Ct);
        var chain = new Chain();
        var device = Guid.NewGuid();
        var write = Make.Write(device, 1, OfflineDataClass.GcMessage, "gc-1", Make.Message("a"));

        await OfflineSyncDb.NewProcessor(db.DataSource, chain).ProcessAsync(Make.Batch(device, write), Ct);

        var entry = Assert.Single(chain.Entries);
        Assert.Equal(PostgresOfflineMergeAudit.AuditKind, entry.Kind);
        using var payload = JsonDocument.Parse(entry.Payload);
        var digest = payload.RootElement.GetProperty("digest").GetString();
        await using var cmd = db.DataSource.CreateCommand("SELECT audit_digest FROM offline_merge_audit WHERE write_id = $1");
        cmd.Parameters.AddWithValue(write.WriteId);
        Assert.Equal(digest, (string?)await cmd.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task A_failing_chain_append_rolls_the_whole_write_back()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        await using var db = await OfflineSyncDb.CreateAsync(Ct);
        var device = Guid.NewGuid();
        var batch = Make.Batch(device, Make.Write(device, 1, OfflineDataClass.GcMessage, "gc-1", Make.Message("a")));

        await Assert.ThrowsAnyAsync<Exception>(() => OfflineSyncDb.NewProcessor(db.DataSource, new Chain(fail: true)).ProcessAsync(batch, Ct).AsTask());

        Assert.Equal(0, await db.CountAsync("offline_gc_log"));
        Assert.Equal(0, await db.CountAsync("offline_merge_audit"));
    }
}
