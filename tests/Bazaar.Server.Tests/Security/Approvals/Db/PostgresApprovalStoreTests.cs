using System.Collections.Immutable;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Approvals.Db;
using Bazaar.Server.Security.Taint;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Tests.Security.Approvals.Db;

/// <summary>PostgresApprovalStore against a real PostgreSQL: insert, read back, compare-and-set, and the table CHECKs (doc 15).</summary>
public sealed class PostgresApprovalStoreTests
{
    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");


    private static readonly DateTimeOffset _t0 = new(2026, 10, 26, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Hash(byte seed) => Enumerable.Range(0, 32).Select(i => (byte)(seed + i)).ToArray();

    private static byte[] Signature(byte seed) => Enumerable.Range(0, 64).Select(i => (byte)(seed ^ i)).ToArray();

    private static ApprovalRequest NewPending(Guid id, string agentId = "agent:charles") => new(
        Id: id,
        AgentId: agentId,
        SessionId: Guid.Parse("11111111-2222-3333-4444-555555555555"),
        Tool: "github.merge",
        Target: null,
        ArgsHash: Hash(7),
        PayloadJson: "{\"path\": \"notes/a.md\"}",
        TaintSources: ImmutableArray<TaintSource>.Empty,
        Status: ApprovalStatus.Pending,
        RequestedAt: _t0,
        ExpiresAt: _t0.AddHours(24));

    private static ApprovalRequest Approved(ApprovalRequest pending, byte signatureSeed) => pending with
    {
        Status = ApprovalStatus.Approved,
        DecidedBy = "owner",
        DeviceId = "device-1",
        DecidedAt = _t0.AddMinutes(5),
        Signature = Signature(signatureSeed),
    };

    private static void AssertSameRow(ApprovalRequest expected, ApprovalRequest actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.AgentId, actual.AgentId);
        Assert.Equal(expected.SessionId, actual.SessionId);
        Assert.Equal(expected.Tool, actual.Tool);
        Assert.Equal(expected.Target, actual.Target);
        Assert.Equal(expected.ArgsHash, actual.ArgsHash);
        Assert.Equal(expected.PayloadJson, actual.PayloadJson);
        Assert.Equal(expected.TaintSources.Length, actual.TaintSources.Length);
        for (var i = 0; i < expected.TaintSources.Length; i++)
            Assert.Equal(expected.TaintSources[i], actual.TaintSources[i]);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.RequestedAt, actual.RequestedAt);
        Assert.Equal(expected.ExpiresAt, actual.ExpiresAt);
        Assert.Equal(expected.DecidedBy, actual.DecidedBy);
        Assert.Equal(expected.DeviceId, actual.DeviceId);
        Assert.Equal(expected.DecidedAt, actual.DecidedAt);
        Assert.Equal(expected.Signature, actual.Signature);
        Assert.Equal(expected.ConsumedAt, actual.ConsumedAt);
    }

    [Fact]
    public async Task Granted_reader_lists_only_this_agents_approved_unexpired_unconsumed_rows()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var now = _t0.AddHours(1);

        var live = Approved(NewPending(Guid.NewGuid()), signatureSeed: 1) with { Tool = "mail.send" };
        var expired = Approved(NewPending(Guid.NewGuid()), signatureSeed: 2) with { Tool = "old.tool", ExpiresAt = now.AddMinutes(-1) };
        var used = Approved(NewPending(Guid.NewGuid()), signatureSeed: 3) with { Tool = "used.tool", Status = ApprovalStatus.Consumed, ConsumedAt = now.AddMinutes(-5) };
        var otherAgent = Approved(NewPending(Guid.NewGuid(), agentId: "agent:someone-else"), signatureSeed: 4) with { Tool = "other.tool" };
        var pending = NewPending(Guid.NewGuid()) with { Tool = "pending.tool" };

        foreach (var row in new[] { live, expired, used, otherAgent, pending })
            await store.InsertAsync(row, Ct);

        var granted = await store.ListGrantedAsync("agent:charles", [live.SessionId], now, Ct);

        var only = Assert.Single(granted);
        Assert.Equal("mail.send", only.Tool);
        Assert.Equal(live.ExpiresAt, only.ExpiresAt);

        // Another active session of the same agent sees none of these rows, and an empty session set reads nothing.
        Assert.Empty(await store.ListGrantedAsync("agent:charles", [Guid.NewGuid()], now, Ct));
        Assert.Empty(await store.ListGrantedAsync("agent:charles", Array.Empty<Guid>(), now, Ct));
    }

    [Fact]
    public async Task Hash_lookup_finds_only_the_newest_live_row_with_that_agent_tool_hash_and_status()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var now = _t0.AddHours(1);

        var older = Approved(NewPending(Guid.NewGuid()), signatureSeed: 1);
        var newer = Approved(NewPending(Guid.NewGuid()) with { RequestedAt = _t0.AddMinutes(30) }, signatureSeed: 2);
        var expired = Approved(NewPending(Guid.NewGuid()) with { ArgsHash = Hash(9), ExpiresAt = now.AddMinutes(-1) }, signatureSeed: 3);
        var otherAgent = Approved(NewPending(Guid.NewGuid(), agentId: "agent:someone-else") with { ArgsHash = Hash(11) }, signatureSeed: 4);
        var pending = NewPending(Guid.NewGuid()) with { ArgsHash = Hash(13) };
        foreach (var row in new[] { older, newer, expired, otherAgent, pending })
            await store.InsertAsync(row, Ct);

        var found = await store.FindAsync("agent:charles", "github.merge", Hash(7), ApprovalStatus.Approved, now, Ct);
        Assert.Equal(newer.Id, found?.Id);
        Assert.Null(await store.FindAsync("agent:charles", "github.merge", Hash(9), ApprovalStatus.Approved, now, Ct));
        Assert.Null(await store.FindAsync("agent:charles", "github.merge", Hash(11), ApprovalStatus.Approved, now, Ct));
        Assert.Null(await store.FindAsync("agent:charles", "github.push", Hash(7), ApprovalStatus.Approved, now, Ct));
        Assert.Equal(pending.Id, (await store.FindAsync("agent:charles", "github.merge", Hash(13), ApprovalStatus.Pending, now, Ct))?.Id);
        Assert.Null(await store.FindAsync("agent:charles", "github.merge", Hash(13), ApprovalStatus.Approved, now, Ct));
    }

    [Fact]
    public async Task The_chat_the_note_and_the_revoked_status_round_trip()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var gc = Guid.NewGuid();
        var pending = NewPending(Guid.NewGuid()) with { GcId = gc, Note = "OwnerApprovalRequired" };
        await store.InsertAsync(pending, Ct);
        var approved = Approved(pending, signatureSeed: 5);
        Assert.True(await store.TryReplaceAsync(pending.Id, ApprovalStatus.Pending, approved, Ct));
        var revoked = approved with { Status = ApprovalStatus.Revoked, DecidedAt = _t0.AddMinutes(9), Signature = Signature(6) };
        Assert.True(await store.TryReplaceAsync(pending.Id, ApprovalStatus.Approved, revoked, Ct));

        var read = await store.GetAsync(pending.Id, Ct);

        Assert.Equal(ApprovalStatus.Revoked, read?.Status);
        Assert.Equal(gc, read?.GcId);
        Assert.Equal("OwnerApprovalRequired", read?.Note);
        Assert.Null(await store.FindAsync("agent:charles", "github.merge", Hash(7), ApprovalStatus.Approved, _t0.AddHours(1), Ct));
    }

    [Fact]
    public async Task Insert_then_get_round_trips_every_field()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());

        var consumed = Approved(NewPending(Guid.NewGuid()) with
        {
            Target = "owner/repo#12",
            TaintSources =
            [
                new TaintSource(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), ContentTrust.External, TaintState.Hard),
                new TaintSource(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"), ContentTrust.Agent, TaintState.Soft),
            ],
        }, signatureSeed: 3) with
        {
            Status = ApprovalStatus.Consumed,
            ConsumedAt = _t0.AddMinutes(6),
        };

        await store.InsertAsync(consumed, Ct);
        var read = await store.GetAsync(consumed.Id, Ct);

        Assert.NotNull(read);
        AssertSameRow(consumed, read);
        Assert.Equal(Hash(7), read.ArgsHash);
        Assert.Equal(2, read.TaintSources.Length);
        Assert.Equal(new TaintSource(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), ContentTrust.External, TaintState.Hard), read.TaintSources[0]);
    }

    [Fact]
    public async Task Get_returns_null_for_an_unknown_id()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());

        Assert.Null(await store.GetAsync(Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task Pending_row_reads_back_with_empty_taint_and_no_decision()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var pending = NewPending(Guid.NewGuid());

        await store.InsertAsync(pending, Ct);
        var read = await store.GetAsync(pending.Id, Ct);

        Assert.NotNull(read);
        AssertSameRow(pending, read);
        Assert.True(read.TaintSources.IsEmpty);
        Assert.Null(read.Signature);
    }

    [Fact]
    public async Task TryReplace_returns_false_when_the_expected_status_is_stale()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var pending = NewPending(Guid.NewGuid());
        await store.InsertAsync(pending, Ct);

        var approved = Approved(pending, signatureSeed: 1);
        Assert.True(await store.TryReplaceAsync(pending.Id, ApprovalStatus.Pending, approved, Ct));

        // The row is Approved now, so a caller that still expects Pending must be refused and leave the row alone.
        var denied = Approved(pending, signatureSeed: 2) with { Status = ApprovalStatus.Denied };
        Assert.False(await store.TryReplaceAsync(pending.Id, ApprovalStatus.Pending, denied, Ct));

        var read = await store.GetAsync(pending.Id, Ct);
        Assert.NotNull(read);
        Assert.Equal(ApprovalStatus.Approved, read.Status);
        Assert.Equal(approved.Signature, read.Signature);
    }

    [Fact]
    public async Task TryReplace_returns_false_for_an_unknown_id()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var missing = NewPending(Guid.NewGuid());

        Assert.False(await store.TryReplaceAsync(missing.Id, ApprovalStatus.Pending, Approved(missing, 1), Ct));
        Assert.Null(await store.GetAsync(missing.Id, Ct));
    }

    [Fact]
    public async Task Concurrent_TryReplace_from_pending_has_exactly_one_winner()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var pending = NewPending(Guid.NewGuid());
        await store.InsertAsync(pending, Ct);

        var attempts = Enumerable.Range(0, 10)
            .Select(i => store.TryReplaceAsync(pending.Id, ApprovalStatus.Pending, Approved(pending, (byte)(i + 1)), Ct))
            .ToArray();
        var results = await Task.WhenAll(attempts);

        Assert.Equal(1, results.Count(r => r));
        var read = await store.GetAsync(pending.Id, Ct);
        Assert.NotNull(read);
        Assert.Equal(ApprovalStatus.Approved, read.Status);
    }

    [Fact]
    public async Task Check_refuses_a_consumed_row_without_consumed_at()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var pending = NewPending(Guid.NewGuid());
        await store.InsertAsync(pending, Ct);

        var consumedWithoutTime = Approved(pending, signatureSeed: 4) with { Status = ApprovalStatus.Consumed };
        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            store.TryReplaceAsync(pending.Id, ApprovalStatus.Pending, consumedWithoutTime, Ct));
        Assert.Equal("23514", ex.SqlState); // check_violation

        Assert.Equal(ApprovalStatus.Pending, (await store.GetAsync(pending.Id, Ct))!.Status);
    }

    [Fact]
    public async Task Check_refuses_an_approved_row_without_a_signature()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var pending = NewPending(Guid.NewGuid());
        await store.InsertAsync(pending, Ct);

        var unsigned = Approved(pending, signatureSeed: 5) with { Signature = null };
        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            store.TryReplaceAsync(pending.Id, ApprovalStatus.Pending, unsigned, Ct));
        Assert.Equal("23514", ex.SqlState);
    }

    [Fact]
    public async Task Check_refuses_an_args_hash_that_is_not_32_bytes()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var bad = NewPending(Guid.NewGuid()) with { ArgsHash = new byte[31] };

        var ex = await Assert.ThrowsAsync<PostgresException>(() => store.InsertAsync(bad, Ct));
        Assert.Equal("23514", ex.SqlState);
    }

    [Fact]
    public async Task ListPending_returns_only_pending_unexpired_rows_newest_first()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresApprovalStore(db.DataSource, ApprovalTestDb.NewSealer());
        var older = NewPending(Guid.NewGuid());
        var newer = NewPending(Guid.NewGuid()) with { RequestedAt = _t0.AddMinutes(1) };
        var decided = Approved(NewPending(Guid.NewGuid()), signatureSeed: 1);
        var expired = NewPending(Guid.NewGuid()) with { ExpiresAt = _t0.AddMinutes(10) };
        foreach (var row in new[] { newer, older, decided, expired })
            await store.InsertAsync(row, Ct);

        var now = _t0.AddMinutes(30);
        var pending = await store.ListPendingAsync(now, 10, Ct);

        // Newest first, as IPendingApprovalLister documents (the phone shows the latest request on top).
        Assert.Equal([newer.Id, older.Id], pending.Select(r => r.Id).ToArray());
        Assert.Single(await store.ListPendingAsync(now, 1, Ct));
    }
}
