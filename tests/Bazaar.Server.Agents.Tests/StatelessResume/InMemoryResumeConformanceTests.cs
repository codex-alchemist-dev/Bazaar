using Bazaar.Testing.Kit;
using Bazaar.Testing.Kit.StatelessResume;

namespace Bazaar.Server.Agents.Tests.StatelessResume;

/// <summary>The stateless-resume conformance suite (doc 06) against the in-memory store of the kit.</summary>
public sealed class InMemoryStatelessResumeTests : StatelessResumeConformance
{
    protected override Task<IAgentStoreSet> CreateStoresAsync() => Task.FromResult<IAgentStoreSet>(new InMemoryAgentStores());
}

/// <summary>The turn-step store contract against the in-memory store of the kit.</summary>
public sealed class InMemoryTurnStepStoreTests : TurnStepStoreContract
{
    protected override Task<IAgentStoreSet> CreateStoresAsync() => Task.FromResult<IAgentStoreSet>(new InMemoryAgentStores());
}
