using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Tests.Agents.Data;
using Bazaar.Testing.Kit;
using Bazaar.Testing.Kit.StatelessResume;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Agents.StatelessResume;

/// <summary>The Postgres repositories as one <see cref="IAgentStoreSet"/>, over a class database that has the agent runtime migration.</summary>
internal sealed class PgAgentStoreSet(AgentDb db) : IAgentStoreSet
{
    public ITurnStore Turns { get; } = new TurnRepository(db.DataSource, Souls.SoulDb.Shared);

    public ITurnStepStore Steps { get; } = new TurnStepRepository(db.DataSource, Souls.SoulDb.Shared);

    public ILeaseStore Leases { get; } = new LeaseRepository(db.DataSource);

    public IInboxStore Inbox { get; } = new InboxRepository(db.DataSource);

    public static IAgentStoreSet Create(AgentDb db)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return new PgAgentStoreSet(db);
    }

    public async Task<Guid> NewAgentAsync(CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        await db.ExecAsync("INSERT INTO agent (agent_id, name, state) VALUES (@id, 'resume conformance', 'active')", ("id", id));
        return id;
    }
}

/// <summary>The stateless-resume conformance suite (doc 06) against the Postgres store.</summary>
public sealed class PostgresStatelessResumeTests(AgentDb db) : StatelessResumeConformance, IClassFixture<AgentDb>
{
    protected override Task<IAgentStoreSet> CreateStoresAsync() => Task.FromResult(PgAgentStoreSet.Create(db));
}

/// <summary>The turn-step store contract against the Postgres store.</summary>
public sealed class PostgresTurnStepStoreTests(AgentDb db) : TurnStepStoreContract, IClassFixture<AgentDb>
{
    protected override Task<IAgentStoreSet> CreateStoresAsync() => Task.FromResult(PgAgentStoreSet.Create(db));
}
