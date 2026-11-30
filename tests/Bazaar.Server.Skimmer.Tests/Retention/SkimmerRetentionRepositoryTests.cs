using Bazaar.Server.Skimmer.Data;
using Bazaar.Server.Skimmer.Postgres;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Skimmer.Retention;

/// <summary>The retention deletes on real PostgreSQL: only derived rows go, a labelled decision stays, the GC log is untouched.</summary>
public sealed class SkimmerRetentionRepositoryTests(SkimmerDb db) : IClassFixture<SkimmerDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Guid> DecisionAsync(Guid agentId, Guid gcId, long seq, int ageDays)
    {
        var id = Guid.CreateVersion7();
        await new WakeDecisionRepository(db.DataSource).InsertAsync(
            new NewWakeDecision(id, gcId, seq, agentId, "default", "defer", true, null, null, null, "score-1"), ct: Ct);
        await BackdateAsync("wake_decisions", id, ageDays);
        return id;
    }

    private async Task<Guid> LabelAsync(Guid decisionId, int ageDays)
    {
        var id = Guid.CreateVersion7();
        await new GateLabelRepository(db.DataSource).InsertAsync(new NewGateLabel(id, decisionId, "should_wake", "owner_review", Guid.CreateVersion7()), ct: Ct);
        await BackdateAsync("gate_labels", id, ageDays);
        return id;
    }

    private async Task BackdateAsync(string table, Guid id, int ageDays)
    {
        await using var cmd = db.DataSource.CreateCommand($"UPDATE {table} SET created_at = now() - make_interval(days => $2) WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(ageDays);
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    private async Task<long> CountAsync(string table, Guid id)
    {
        await using var cmd = db.DataSource.CreateCommand($"SELECT count(*) FROM {table} WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task Old_unlabelled_decisions_go_and_labelled_or_recent_ones_stay()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var repo = new SkimmerRetentionRepository(db.DataSource);
        var agentId = await db.CreateAgentAsync();
        var (gcId, seq) = await db.CreateGcEventAsync();
        var oldPlain = await DecisionAsync(agentId, gcId, seq, 200);
        var (gc2, seq2) = await db.CreateGcEventAsync();
        var oldLabelled = await DecisionAsync(agentId, gc2, seq2, 200);
        await LabelAsync(oldLabelled, 1);
        var (gc3, seq3) = await db.CreateGcEventAsync();
        var recent = await DecisionAsync(agentId, gc3, seq3, 1);

        var cutoff = DateTimeOffset.UtcNow.AddDays(-90);
        Assert.True(await repo.PruneDecisionsAsync(cutoff, 500, Ct) >= 1);

        Assert.Equal(0, await CountAsync("wake_decisions", oldPlain));
        Assert.Equal(1, await CountAsync("wake_decisions", oldLabelled));
        Assert.Equal(1, await CountAsync("wake_decisions", recent));
        await using var log = db.DataSource.CreateCommand("SELECT count(*) FROM gc_event WHERE gc_id = $1");
        log.Parameters.AddWithValue(gcId);
        Assert.Equal(1L, await log.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task A_label_goes_only_when_it_and_its_decision_are_old_and_then_the_decision_can_follow()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var repo = new SkimmerRetentionRepository(db.DataSource);
        var agentId = await db.CreateAgentAsync();
        var (gcId, seq) = await db.CreateGcEventAsync();
        var oldDecision = await DecisionAsync(agentId, gcId, seq, 200);
        var oldLabel = await LabelAsync(oldDecision, 150);
        var (gc2, seq2) = await db.CreateGcEventAsync();
        var recentDecision = await DecisionAsync(agentId, gc2, seq2, 5);
        var oldLabelOnRecent = await LabelAsync(recentDecision, 150);

        var cutoff = DateTimeOffset.UtcNow.AddDays(-90);
        Assert.True(await repo.PruneLabelsAsync(cutoff, 500, Ct) >= 1);
        Assert.Equal(0, await CountAsync("gate_labels", oldLabel));
        Assert.Equal(1, await CountAsync("gate_labels", oldLabelOnRecent));

        Assert.True(await repo.PruneDecisionsAsync(cutoff, 500, Ct) >= 1);
        Assert.Equal(0, await CountAsync("wake_decisions", oldDecision));
        Assert.Equal(1, await CountAsync("wake_decisions", recentDecision));
    }

    [Fact]
    public async Task The_batch_size_bounds_one_delete()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var repo = new SkimmerRetentionRepository(db.DataSource);
        var agentId = await db.CreateAgentAsync();
        for (var i = 0; i < 3; i++)
        {
            var (gcId, seq) = await db.CreateGcEventAsync();
            await DecisionAsync(agentId, gcId, seq, 400);
        }

        Assert.True(await repo.PruneDecisionsAsync(DateTimeOffset.UtcNow.AddDays(-365), 2, Ct) <= 2);
    }
}
