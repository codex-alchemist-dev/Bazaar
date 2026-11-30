using System.Data.Common;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.IssueFiler.Postgres;
using Bazaar.Server.Security.Audit;
using Bazaar.Testing.Postgres;
using Cdax.Core;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.IssueFiler.Postgres.Tests;

public sealed class LedgerTests : IAsyncLifetime
{
    private static readonly Principal _actor = Principal.Service("issue-filer");
    private PgTestDatabase? _db;
    private readonly RecordingAudit _audit = new();
    private PostgresIssueLedger _ledger = null!;

    public async ValueTask InitializeAsync()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        _db = await PgTestDatabase.CreateAsync(
            "issueledger",
            async (ds, token) => await new MigrationRunner(ds).MigrateAsync(
                new EmbeddedMigrationSource(typeof(PostgresIssueLedger).Assembly), MigrateCommand.CurrentProvider(), token).ConfigureAwait(false),
            TestContext.Current.CancellationToken);
        _ledger = new PostgresIssueLedger(_db.DataSource, _audit);
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is not null)
        {
            await _db.DisposeAsync();
        }
    }

    private static LedgerAppend Row(string fp, string evt = LedgerEvents.Received, string? sink = null, string? dest = null) =>
        new(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero), fp, "kodo.incident", "issue-filer-source-kodo", evt, _actor, sink, dest);

    [Fact]
    public async Task Each_append_writes_one_audit_entry_with_the_digest_in_the_same_transaction()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await _ledger.AppendAsync(Row("fp-a"), ct);
        var second = await _ledger.AppendAsync(Row("fp-a", LedgerEvents.Held), ct);

        Assert.Equal(2, _audit.Entries.Count);
        Assert.All(_audit.Entries, e => Assert.Equal("issuefiler.ledger.appended", e.Kind));
        Assert.Contains(Convert.ToHexString(second.Digest.Span).ToLowerInvariant(), _audit.Entries[1].Payload);
        Assert.Contains($"\"seq\":{first.Seq}", _audit.Entries[0].Payload);
        Assert.Null(await _ledger.VerifyDigestsAsync(ct));
        Assert.True((await _ledger.ProveAsync(first.Seq, ct)).DigestMatches);
    }

    [Fact]
    public async Task A_failed_audit_append_rolls_the_ledger_row_back()
    {
        var ct = TestContext.Current.CancellationToken;
        _audit.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _ledger.AppendAsync(Row("fp-r"), ct));

        _audit.Fail = false;
        Assert.Empty(await ToListAsync(_ledger.ReadAsync(new LedgerQuery(), ct)));
    }

    [Fact]
    public async Task Update_delete_and_truncate_are_rejected()
    {
        var ct = TestContext.Current.CancellationToken;
        await _ledger.AppendAsync(Row("fp-b"), ct);

        foreach (var sql in new[] { "UPDATE issue_ledger SET reason = 'x'", "DELETE FROM issue_ledger", "TRUNCATE issue_ledger" })
        {
            await using var cmd = _db!.DataSource.CreateCommand(sql);
            await Assert.ThrowsAsync<PostgresException>(async () => await cmd.ExecuteNonQueryAsync(ct));
        }
    }

    [Fact]
    public async Task A_second_filed_row_for_the_same_fingerprint_sink_and_destination_conflicts()
    {
        var ct = TestContext.Current.CancellationToken;
        await _ledger.AppendAsync(Row("fp-c", LedgerEvents.Filed, "issue-filer-sink-github", "o/r"), ct);

        await Assert.ThrowsAsync<LedgerConflictException>(async () =>
            await _ledger.AppendAsync(Row("fp-c", LedgerEvents.Filed, "issue-filer-sink-github", "o/r"), ct));
        await _ledger.AppendAsync(Row("fp-c", LedgerEvents.Filed, "issue-filer-sink-github", "o/other"), ct);
        await _ledger.AppendAsync(Row("fp-c", LedgerEvents.Commented, "issue-filer-sink-github", "o/r"), ct);
        Assert.Equal(3, _audit.Entries.Count);
    }

    [Fact]
    public async Task Concurrent_appends_all_land_with_valid_digests()
    {
        var ct = TestContext.Current.CancellationToken;

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => _ledger.AppendAsync(Row($"fp-{i}"), ct).AsTask()));

        Assert.Null(await _ledger.VerifyDigestsAsync(ct));
        var all = new List<LedgerEntry>();
        await foreach (var e in _ledger.ReadAsync(new LedgerQuery(), ct))
        {
            all.Add(e);
        }

        Assert.Equal(20, all.Count);
    }

    [Fact]
    public async Task Reads_filter_by_fingerprint_event_and_position()
    {
        var ct = TestContext.Current.CancellationToken;
        var a = await _ledger.AppendAsync(Row("fp-x"), ct);
        await _ledger.AppendAsync(Row("fp-y"), ct);
        await _ledger.AppendAsync(Row("fp-x", LedgerEvents.Deferred), ct);

        var byFp = await ToListAsync(_ledger.ReadAsync(new LedgerQuery(Fingerprint: "fp-x"), ct));
        var byEvent = await ToListAsync(_ledger.ReadAsync(new LedgerQuery(Event: LedgerEvents.Deferred), ct));
        var after = await ToListAsync(_ledger.ReadAsync(new LedgerQuery(AfterSeq: a.Seq), ct));

        Assert.Equal(2, byFp.Count);
        Assert.Single(byEvent);
        Assert.Equal(2, after.Count);
    }

    [Fact]
    public async Task An_unknown_event_or_a_short_detail_hash_is_refused_before_the_database()
    {
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<ArgumentException>(async () => await _ledger.AppendAsync(Row("fp-z", "bogus"), ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await _ledger.AppendAsync(Row("fp-z") with { DetailHash = new byte[5] }, ct));
    }

    [Fact]
    public async Task A_tampered_row_fails_its_digest_check()
    {
        var ct = TestContext.Current.CancellationToken;
        var row = await _ledger.AppendAsync(Row("fp-t"), ct);
        await using (var disable = _db!.DataSource.CreateCommand("ALTER TABLE issue_ledger DISABLE TRIGGER issue_ledger_no_update_delete"))
        {
            await disable.ExecuteNonQueryAsync(ct);
        }

        await using (var tamper = _db.DataSource.CreateCommand("UPDATE issue_ledger SET reason = 'edited'"))
        {
            await tamper.ExecuteNonQueryAsync(ct);
        }

        Assert.False((await _ledger.ProveAsync(row.Seq, ct)).DigestMatches);
        Assert.Equal(row.Seq, await _ledger.VerifyDigestsAsync(ct));
    }

    [Fact]
    public void The_digest_changes_when_any_field_changes_and_ignores_the_sequence_number()
    {
        var row = new LedgerEntry(1, DateTimeOffset.UnixEpoch, "fp", "k", "s", "filed", null, null, null, null, null, null, "service:x", default, default);

        var baseline = LedgerDigest.Compute(row);

        Assert.NotEqual(baseline, LedgerDigest.Compute(row with { Reason = "r" }));
        Assert.NotEqual(baseline, LedgerDigest.Compute(row with { SinkId = "" }));
        Assert.Equal(baseline, LedgerDigest.Compute(row with { Seq = 99 }));
    }

    private static async Task<List<LedgerEntry>> ToListAsync(IAsyncEnumerable<LedgerEntry> source)
    {
        var list = new List<LedgerEntry>();
        await foreach (var e in source)
        {
            list.Add(e);
        }

        return list;
    }
}

internal sealed class RecordingAudit : ITransactionalAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Fail { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        Entries.Add(e);
        return Task.CompletedTask;
    }

    public Task AppendInTransactionAsync(DbConnection conn, DbTransaction tx, AuditEntry e, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("audit down");
        }

        Entries.Add(e);
        return Task.CompletedTask;
    }
}
