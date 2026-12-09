using System.Text;
using System.Text.Json.Nodes;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Tests.Souls;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Ryusei;

/// <summary>ryusei_trigger.spec and ryusei_fire.cause are sealed (doc 63 section 9, class A): ciphertext at rest, opened on read, old plain rows read; the trigger spec backfill is resumable.</summary>
public sealed class RyuseiSealTests(RyuseiSealDb db) : IClassFixture<RyuseiSealDb>
{
    private const string _canary = "CANARY-ryusei-seal-5521";
    private static readonly DateTimeOffset _instant = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private static string Latin1(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    private static NewRyuseiTrigger NewTrigger(string specJson) => new(
        Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), RyuseiTriggerKind.Timer, [Guid.CreateVersion7()], "check the build", specJson,
        TaskId: null, AttachGcId: null, RyuseiPingMode.None, NextFireAt: _instant, MaxFires: null, ExpiresAt: null, ChainDepth: 0);

    private async Task InsertAsync(RyuseiTriggerRepository repo, NewRyuseiTrigger trigger)
    {
        await using var conn = await db.DataSource.OpenConnectionAsync(Ct);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await repo.InsertAsync(tx, trigger, Ct);
        await tx.CommitAsync(Ct);
    }

    private async Task<Guid> InsertPlainTriggerAsync(string spec)
    {
        await using var cmd = db.DataSource.CreateCommand("""
            INSERT INTO ryusei_trigger (project_id, created_by, kind, target_agent_ids, purpose, spec, ping_mode, state)
            VALUES ($1, $2, 'timer', $3, 'old', $4::jsonb, 'none', 'active') RETURNING trigger_id
            """);
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        cmd.Parameters.AddWithValue(new[] { Guid.CreateVersion7() });
        cmd.Parameters.AddWithValue(spec);
        return (Guid)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task A_trigger_spec_is_stored_as_ciphertext_and_read_back_as_text()
    {
        SkipWithoutDatabase();
        var repo = new RyuseiTriggerRepository(db.DataSource, SoulDb.NewSealer());
        var trigger = NewTrigger($$"""{"note":"{{_canary}}"}""");
        await InsertAsync(repo, trigger);

        await using (var cmd = db.DataSource.CreateCommand("SELECT spec, spec_ct, spec_nonce, spec_key_id FROM ryusei_trigger WHERE trigger_id = $1"))
        {
            cmd.Parameters.AddWithValue(trigger.TriggerId);
            await using var reader = await cmd.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            Assert.True(reader.IsDBNull(0));
            Assert.DoesNotContain(_canary, Latin1(reader.GetFieldValue<byte[]>(1)), StringComparison.Ordinal);
            Assert.False(reader.IsDBNull(2));
            Assert.False(reader.IsDBNull(3));
        }

        Assert.Contains(_canary, (await repo.GetAsync(trigger.TriggerId, Ct))!.SpecJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sealed_spec_moved_to_another_trigger_fails_closed()
    {
        SkipWithoutDatabase();
        var repo = new RyuseiTriggerRepository(db.DataSource, SoulDb.NewSealer());
        var a = NewTrigger($$"""{"note":"{{_canary}}"}""");
        var b = NewTrigger("{}");
        await InsertAsync(repo, a);
        await InsertAsync(repo, b);
        await using (var cmd = db.DataSource.CreateCommand("""
            UPDATE ryusei_trigger AS d SET spec_ct = s.spec_ct, spec_nonce = s.spec_nonce, spec_key_id = s.spec_key_id
            FROM ryusei_trigger AS s WHERE d.trigger_id = $1 AND s.trigger_id = $2
            """))
        {
            cmd.Parameters.AddWithValue(b.TriggerId);
            cmd.Parameters.AddWithValue(a.TriggerId);
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        await Assert.ThrowsAsync<ColumnSealException>(() => repo.GetAsync(b.TriggerId, Ct));
    }

    [Fact]
    public async Task Plain_and_sealed_specs_read_correctly_and_the_backfill_seals_the_plain_ones_once()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var repo = new RyuseiTriggerRepository(db.DataSource, sealer);
        var plain = new List<Guid>();
        for (var i = 0; i < 3; i++)
            plain.Add(await InsertPlainTriggerAsync($$"""{"note":"{{_canary}}{{i}}"}"""));
        var sealedTrigger = NewTrigger($$"""{"note":"{{_canary}}s"}""");
        await InsertAsync(repo, sealedTrigger);

        for (var i = 0; i < 3; i++)
            Assert.Contains(_canary + i, (await repo.GetAsync(plain[i], Ct))!.SpecJson, StringComparison.Ordinal);
        Assert.Contains(_canary + "s", (await repo.GetAsync(sealedTrigger.TriggerId, Ct))!.SpecJson, StringComparison.Ordinal);

        // Batch size 2 over three plain rows forces several rounds (other tests' plain rows in the shared table are sealed too).
        Assert.True(await ColumnBackfill.RunAsync(db.DataSource, sealer, RyuseiTriggerRepository.BackfillSpec, batchSize: 2, Ct) >= 3);
        Assert.Equal(0, await ColumnBackfill.RunAsync(db.DataSource, sealer, RyuseiTriggerRepository.BackfillSpec, batchSize: 2, Ct));

        await using (var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM ryusei_trigger WHERE spec IS NOT NULL"))
            Assert.Equal(0L, await cmd.ExecuteScalarAsync(Ct));
        for (var i = 0; i < 3; i++)
            Assert.Contains(_canary + i, (await repo.GetAsync(plain[i], Ct))!.SpecJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fire_cause_is_stored_as_ciphertext_read_back_as_text_and_a_plain_old_cause_still_reads()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var repo = new RyuseiTriggerRepository(db.DataSource, sealer);
        var trigger = NewTrigger("{}");
        await InsertAsync(repo, trigger);
        var fireId = Guid.CreateVersion7();
        await using (var conn = await db.DataSource.OpenConnectionAsync(Ct))
        await using (var tx = await conn.BeginTransactionAsync(Ct))
        {
            Assert.True(await RyuseiFireRepository.InsertAsync(tx, sealer, fireId, trigger.TriggerId, _instant, "woke", new JsonObject { ["why"] = _canary }, _instant, Ct));
            await tx.CommitAsync(Ct);
        }

        await using (var cmd = db.DataSource.CreateCommand("SELECT cause, cause_ct, cause_nonce, cause_key_id FROM ryusei_fire WHERE fire_id = $1"))
        {
            cmd.Parameters.AddWithValue(fireId);
            await using var reader = await cmd.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            Assert.True(reader.IsDBNull(0));
            Assert.DoesNotContain(_canary, Latin1(reader.GetFieldValue<byte[]>(1)), StringComparison.Ordinal);
            Assert.False(reader.IsDBNull(2));
            Assert.False(reader.IsDBNull(3));
        }

        Assert.Contains(_canary, await RyuseiFireRepository.ReadCauseAsync(db.DataSource, sealer, fireId, Ct), StringComparison.Ordinal);

        // A fire written before ryusei/0004 keeps its plain cause. The table is append-only, so it is read as stored.
        Guid oldFire;
        await using (var cmd = db.DataSource.CreateCommand(
            "INSERT INTO ryusei_fire (trigger_id, scheduled_for, outcome, cause) VALUES ($1, $2, 'woke', $3::jsonb) RETURNING fire_id"))
        {
            cmd.Parameters.AddWithValue(trigger.TriggerId);
            cmd.Parameters.AddWithValue(_instant.AddHours(1));
            cmd.Parameters.AddWithValue($$"""{"why":"{{_canary}}-old"}""");
            oldFire = (Guid)(await cmd.ExecuteScalarAsync(Ct))!;
        }

        Assert.Contains(_canary + "-old", await RyuseiFireRepository.ReadCauseAsync(db.DataSource, sealer, oldFire, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sealed_fire_cause_moved_to_another_fire_fails_closed()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var repo = new RyuseiTriggerRepository(db.DataSource, sealer);
        var trigger = NewTrigger("{}");
        await InsertAsync(repo, trigger);
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        await using (var conn = await db.DataSource.OpenConnectionAsync(Ct))
        await using (var tx = await conn.BeginTransactionAsync(Ct))
        {
            await RyuseiFireRepository.InsertAsync(tx, sealer, first, trigger.TriggerId, _instant, "woke", new JsonObject { ["why"] = _canary }, _instant, Ct);
            await RyuseiFireRepository.InsertAsync(tx, sealer, second, trigger.TriggerId, _instant.AddHours(1), "woke", new JsonObject(), _instant, Ct);
            await tx.CommitAsync(Ct);
        }

        // ryusei_fire is append-only, so the move is staged with the trigger disabled for this session, as an attacker with the owner role could.
        await using (var conn = await db.DataSource.OpenConnectionAsync(Ct))
        {
            await using (var off = new Npgsql.NpgsqlCommand("ALTER TABLE ryusei_fire DISABLE TRIGGER ryusei_fire_append_only", conn))
                await off.ExecuteNonQueryAsync(Ct);
            await using (var move = new Npgsql.NpgsqlCommand("""
                UPDATE ryusei_fire AS d SET cause_ct = s.cause_ct, cause_nonce = s.cause_nonce, cause_key_id = s.cause_key_id
                FROM ryusei_fire AS s WHERE d.fire_id = $1 AND s.fire_id = $2
                """, conn) { Parameters = { new() { Value = second }, new() { Value = first } } })
                await move.ExecuteNonQueryAsync(Ct);
            await using (var on = new Npgsql.NpgsqlCommand("ALTER TABLE ryusei_fire ENABLE TRIGGER ryusei_fire_append_only", conn))
                await on.ExecuteNonQueryAsync(Ct);
        }

        await Assert.ThrowsAsync<ColumnSealException>(() => RyuseiFireRepository.ReadCauseAsync(db.DataSource, sealer, second, Ct));
    }
}
