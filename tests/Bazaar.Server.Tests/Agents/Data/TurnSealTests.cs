using System.Text;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Tests.Souls;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Agents.Data;

/// <summary>turn_step.response and turn.context_manifest are sealed (doc 63 section 9, class A): ciphertext at rest, opened on read, old plain rows read until the backfill seals them.</summary>
public sealed class TurnSealTests(AgentDb db) : IClassFixture<AgentDb>
{
    private const string _canary = "CANARY-turn-seal-3318";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private async Task<Guid> NewAgentAsync()
    {
        var agent = Guid.CreateVersion7();
        await db.ExecAsync("INSERT INTO agent (agent_id, name, state) VALUES (@id, 'seal test', 'active')", ("id", agent));
        return agent;
    }

    /// <summary>A turn as the runtime wrote it before agent_turns/0005: the manifest in the plain column.</summary>
    private async Task<Guid> InsertPlainTurnAsync(Guid agent, string manifest)
    {
        var id = Guid.CreateVersion7();
        await db.ExecAsync(
            "INSERT INTO turn (turn_id, agent_id, session_id, role, wake_reason, context_manifest) VALUES (@id, @agent, @session, 'actor', 'mention', @manifest::jsonb)",
            ("id", id), ("agent", agent), ("session", Guid.CreateVersion7()), ("manifest", manifest));
        return id;
    }

    private async Task<Guid> InsertPlainCompletedStepAsync(Guid turn, int n, string response)
    {
        await db.ExecAsync(
            "INSERT INTO turn_step (turn_id, n, kind, status, request_hash, response, completed_at) VALUES (@turn, @n, 'model', 'completed', 'sha256:x', @response::jsonb, now())",
            ("turn", turn), ("n", n), ("response", response));
        return turn;
    }

    private static string Latin1(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    [Fact]
    public async Task A_step_response_is_stored_as_ciphertext_and_read_back_as_text()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var turns = new TurnRepository(db.DataSource, sealer);
        var steps = new TurnStepRepository(db.DataSource, sealer);
        var turn = await turns.StartAsync(new TurnStart(await NewAgentAsync(), Guid.CreateVersion7(), TurnRole.Actor, "mention"), Ct);
        var n = await steps.BeginAsync(turn, TurnStepKind.Model, "sha256:a", ct: Ct);
        var response = $$"""{"text":"{{_canary}}"}""";
        Assert.True(await steps.CompleteAsync(turn, n, response, Ct));

        await using (var cmd = db.DataSource.CreateCommand("SELECT response, response_ct, response_nonce, response_key_id FROM turn_step WHERE turn_id = $1"))
        {
            cmd.Parameters.AddWithValue(turn);
            await using var reader = await cmd.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            Assert.True(reader.IsDBNull(0));
            Assert.DoesNotContain(_canary, Latin1(reader.GetFieldValue<byte[]>(1)), StringComparison.Ordinal);
            Assert.False(reader.IsDBNull(2));
            Assert.False(reader.IsDBNull(3));
        }

        var listed = Assert.Single(await steps.ListAsync(turn, Ct));
        Assert.Contains(_canary, listed.ResponseJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sealed_step_response_moved_to_another_step_fails_closed()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var turns = new TurnRepository(db.DataSource, sealer);
        var steps = new TurnStepRepository(db.DataSource, sealer);
        var turn = await turns.StartAsync(new TurnStart(await NewAgentAsync(), Guid.CreateVersion7(), TurnRole.Actor, "mention"), Ct);
        var first = await steps.BeginAsync(turn, TurnStepKind.Model, "sha256:a", ct: Ct);
        var second = await steps.BeginAsync(turn, TurnStepKind.Model, "sha256:b", ct: Ct);
        await steps.CompleteAsync(turn, first, $$"""{"text":"{{_canary}}"}""", Ct);
        await steps.CompleteAsync(turn, second, "{}", Ct);
        await db.ExecAsync(
            "UPDATE turn_step AS d SET response_ct = s.response_ct, response_nonce = s.response_nonce, response_key_id = s.response_key_id FROM turn_step AS s WHERE d.turn_id = s.turn_id AND d.n = 2 AND s.n = 1");

        await Assert.ThrowsAsync<ColumnSealException>(() => steps.ListAsync(turn, Ct));
    }

    [Fact]
    public async Task Plain_and_sealed_step_responses_in_one_turn_read_correctly_and_the_backfill_seals_the_plain_ones_once()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var turns = new TurnRepository(db.DataSource, sealer);
        var steps = new TurnStepRepository(db.DataSource, sealer);
        var turn = await turns.StartAsync(new TurnStart(await NewAgentAsync(), Guid.CreateVersion7(), TurnRole.Actor, "mention"), Ct);
        for (var n = 1; n <= 3; n++)
            await InsertPlainCompletedStepAsync(turn, n, $$"""{"old":"{{_canary}}{{n}}"}""");
        var sealedN = await steps.BeginAsync(turn, TurnStepKind.Model, "sha256:new", ct: Ct);
        await steps.CompleteAsync(turn, sealedN, $$"""{"new":"{{_canary}}"}""", Ct);

        var mixed = await steps.ListAsync(turn, Ct);
        Assert.Equal(4, mixed.Count);
        Assert.All(mixed.Where(s => s.N <= 3), s => Assert.Contains(_canary + s.N, s.ResponseJson, StringComparison.Ordinal));
        Assert.Contains(_canary, mixed[3].ResponseJson, StringComparison.Ordinal);

        // Batch size 2 over three plain rows forces several rounds (other rows of the shared table are sealed too).
        Assert.True(await ColumnBackfill.RunAsync(db.DataSource, sealer, TurnStepRepository.BackfillSpec, batchSize: 2, Ct) >= 3);
        Assert.Equal(0, await ColumnBackfill.RunAsync(db.DataSource, sealer, TurnStepRepository.BackfillSpec, batchSize: 2, Ct));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM turn_step WHERE response IS NOT NULL"));

        var after = await steps.ListAsync(turn, Ct);
        Assert.Equal(mixed.Select(s => s.ResponseJson), after.Select(s => s.ResponseJson));
    }

    [Fact]
    public async Task A_reused_abandoned_model_response_is_opened()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var turns = new TurnRepository(db.DataSource, sealer);
        var steps = new TurnStepRepository(db.DataSource, sealer);
        var agent = await NewAgentAsync();
        var turn = await turns.StartAsync(new TurnStart(agent, Guid.CreateVersion7(), TurnRole.Actor, "mention"), Ct);
        var n = await steps.BeginAsync(turn, TurnStepKind.Model, "sha256:reuse-seal", ct: Ct);
        await steps.CompleteAsync(turn, n, $$"""{"text":"{{_canary}}"}""", Ct);
        await turns.EndAsync(turn, TurnStatus.Abandoned, Ct);

        var found = await steps.FindAbandonedModelResponseAsync(agent, "sha256:reuse-seal", Ct);

        Assert.Contains(_canary, found, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_context_manifest_is_stored_as_ciphertext_and_read_back_as_text()
    {
        SkipWithoutDatabase();
        var turns = new TurnRepository(db.DataSource, SoulDb.NewSealer());
        var manifest = $$"""{"ids":["{{_canary}}"]}""";
        var turn = await turns.StartAsync(new TurnStart(await NewAgentAsync(), Guid.CreateVersion7(), TurnRole.Actor, "mention", ManifestJson: manifest), Ct);

        await using (var cmd = db.DataSource.CreateCommand("SELECT context_manifest, context_manifest_ct, context_manifest_nonce, context_manifest_key_id FROM turn WHERE turn_id = $1"))
        {
            cmd.Parameters.AddWithValue(turn);
            await using var reader = await cmd.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            Assert.True(reader.IsDBNull(0));
            Assert.DoesNotContain(_canary, Latin1(reader.GetFieldValue<byte[]>(1)), StringComparison.Ordinal);
            Assert.False(reader.IsDBNull(2));
            Assert.False(reader.IsDBNull(3));
        }

        Assert.Equal(manifest, (await turns.GetAsync(turn, Ct))!.ContextManifestJson.Replace(" ", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Setting_the_manifest_later_seals_it_and_a_sealed_manifest_moved_to_another_turn_fails_closed()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var turns = new TurnRepository(db.DataSource, sealer);
        var agent = await NewAgentAsync();
        var a = await turns.StartAsync(new TurnStart(agent, Guid.CreateVersion7(), TurnRole.Actor, "mention"), Ct);
        var b = await turns.StartAsync(new TurnStart(await NewAgentAsync(), Guid.CreateVersion7(), TurnRole.Actor, "mention"), Ct);
        Assert.True(await turns.SetContextManifestAsync(a, $$"""{"ids":["{{_canary}}"]}""", Ct));
        Assert.Contains(_canary, (await turns.GetAsync(a, Ct))!.ContextManifestJson, StringComparison.Ordinal);

        await db.ExecAsync(
            "UPDATE turn AS d SET context_manifest_ct = s.context_manifest_ct, context_manifest_nonce = s.context_manifest_nonce, context_manifest_key_id = s.context_manifest_key_id FROM turn AS s WHERE d.turn_id = @b AND s.turn_id = @a",
            ("a", a), ("b", b));

        await Assert.ThrowsAsync<ColumnSealException>(() => turns.GetAsync(b, Ct));
    }

    [Fact]
    public async Task Plain_and_sealed_manifests_read_correctly_and_the_backfill_seals_the_plain_ones_once()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var turns = new TurnRepository(db.DataSource, sealer);
        var agent = await NewAgentAsync();
        var plainIds = new List<Guid>();
        for (var i = 0; i < 3; i++)
            plainIds.Add(await InsertPlainTurnAsync(agent, $$"""{"ids":["{{_canary}}{{i}}"]}"""));
        var sealedTurn = await turns.StartAsync(new TurnStart(agent, Guid.CreateVersion7(), TurnRole.Actor, "mention", ManifestJson: $$"""{"ids":["{{_canary}}s"]}"""), Ct);

        for (var i = 0; i < 3; i++)
            Assert.Contains(_canary + i, (await turns.GetAsync(plainIds[i], Ct))!.ContextManifestJson, StringComparison.Ordinal);
        Assert.Contains(_canary + "s", (await turns.GetAsync(sealedTurn, Ct))!.ContextManifestJson, StringComparison.Ordinal);

        Assert.True(await ColumnBackfill.RunAsync(db.DataSource, sealer, TurnRepository.BackfillSpec, batchSize: 2, Ct) >= 3);
        Assert.Equal(0, await ColumnBackfill.RunAsync(db.DataSource, sealer, TurnRepository.BackfillSpec, batchSize: 2, Ct));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM turn WHERE context_manifest IS NOT NULL"));

        for (var i = 0; i < 3; i++)
            Assert.Contains(_canary + i, (await turns.GetAsync(plainIds[i], Ct))!.ContextManifestJson, StringComparison.Ordinal);
    }
}
