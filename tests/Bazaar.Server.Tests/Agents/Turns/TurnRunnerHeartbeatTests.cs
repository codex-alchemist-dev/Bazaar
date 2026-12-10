using System.Runtime.CompilerServices;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Gateway;
using Bazaar.Server.Tests.Agents.Data;
using Bazaar.Server.Tests.Agents.Turns.Runner;
using Bazaar.Testing.Postgres;
using static Bazaar.Server.Tests.Agents.Turns.ScriptedModelGateway;

namespace Bazaar.Server.Tests.Agents.Turns;

/// <summary>
/// The lease heartbeat (doc 06, "Slow turns and crashed turns"): one model call longer than the lease must not lose the turn, and a heartbeat that
/// finds the lease taken ends the turn at once as LeaseLost with nothing posted. Found by the whole-install soak (doc 34) and by PR 2677, which raised
/// the lease to 20 minutes by hand for a local model. Against PostgreSQL.
/// </summary>
public sealed class TurnRunnerHeartbeatTests(AgentDb db) : IClassFixture<AgentDb>
{
    private static readonly TimeSpan _shortLease = TimeSpan.FromSeconds(3);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private TurnRunner Runner(IModelGateway gateway, FakePostSink posts) =>
        PgTurnRunner.Create(db.DataSource, gateway, new RecordingToolDispatcher(), new TurnRunnerOptions { LeaseDuration = _shortLease }, posts: posts);

    [Fact]
    public async Task A_model_call_longer_than_the_lease_keeps_the_lease_and_the_turn_completes()
    {
        SkipWithoutDatabase();
        var agent = await new AgentRepository(db.DataSource).CreateAsync("heartbeat", null, Ct);
        var posts = new FakePostSink();
        var gateway = new SlowGateway(new ScriptedModelGateway().Reply(FinalAnswer("Done.")), TimeSpan.FromSeconds(7));
        var run = Runner(gateway, posts).RunAsync(PgTurnRunner.Request(agent, triggerGcId: "gc-hb"), Ct);

        // Four seconds in the lease is already past its three seconds, yet it was renewed, so nobody else can take it.
        await Task.Delay(TimeSpan.FromSeconds(4.5), Ct);
        Assert.False(await new LeaseRepository(db.DataSource).TryAcquireAsync(agent, "someone-else", _shortLease, Ct));

        var outcome = await run;
        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        Assert.Single(posts.Posts);
    }

    [Fact]
    public async Task A_heartbeat_that_finds_the_lease_taken_ends_the_turn_as_lease_lost_and_posts_nothing()
    {
        SkipWithoutDatabase();
        var agent = await new AgentRepository(db.DataSource).CreateAsync("heartbeat-lost", null, Ct);
        var posts = new FakePostSink();
        var gateway = new ScriptedModelGateway().Hold();
        var run = Runner(gateway, posts).RunAsync(PgTurnRunner.Request(agent, triggerGcId: "gc-hb"), Ct);
        await gateway.Held.WaitAsync(Ct);

        // Another holder takes the lease (it is expired in the database clock and the dead holder is recovered).
        await db.ExecAsync("UPDATE agent_lease SET expires_at = now() - interval '1 second' WHERE agent_id = @id", ("id", agent));
        Assert.True(await new LeaseRepository(db.DataSource).TryAcquireAsync(agent, "someone-else", TimeSpan.FromMinutes(5), Ct));

        var outcome = await run.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        Assert.Equal(TurnEndReason.LeaseLost, outcome.Reason);
        Assert.Empty(posts.Posts);
    }

    /// <summary>Waits before it passes the call on, like a model that takes a long time to answer.</summary>
    private sealed class SlowGateway(IModelGateway inner, TimeSpan delay) : IModelGateway
    {
        public Task<EmbeddingResult> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken) => inner.EmbedAsync(request, cancellationToken);

        public async IAsyncEnumerable<ModelEvent> CallAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken);
            await foreach (var e in inner.CallAsync(request, cancellationToken))
                yield return e;
        }
    }
}
