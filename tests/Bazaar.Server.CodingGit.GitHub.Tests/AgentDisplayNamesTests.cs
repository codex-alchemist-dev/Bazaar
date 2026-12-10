using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;

namespace Bazaar.Server.CodingGit.GitHub.Tests;

/// <summary>The default commit author name comes from the agent's own name; the operator's AgentNames entry overrides it (doc 17).</summary>
public sealed class AgentDisplayNamesTests
{
    private sealed class Store(Guid id, string name) : IAgentStore
    {
        public Task<AgentListing?> GetListingAsync(Guid agentId, CancellationToken ct = default) =>
            Task.FromResult(agentId == id ? new AgentListing(id, name) : null);

        public Task<IReadOnlyList<AgentListing>> ListActiveAgentsAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<Guid> CreateAsync(string name, Guid? soulVersionId = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AgentRecord?> GetAsync(Guid agentId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> SetStateAsync(Guid agentId, AgentState fromState, AgentState toState, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static ConfiguredAgentDisplayNames Overrides(string id, string name) => new(new Dictionary<string, string> { [id] = name });

    [Fact]
    public async Task The_agents_own_name_is_the_default()
    {
        var id = Guid.NewGuid();
        var names = new StoreBackedAgentDisplayNames(Overrides("other", "X"), new Store(id, "Charles"));

        Assert.Equal("Charles", await names.FindAsync(id.ToString("D"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_operator_entry_wins()
    {
        var id = Guid.NewGuid();
        var names = new StoreBackedAgentDisplayNames(Overrides(id.ToString("D"), "Charles the Coder"), new Store(id, "Charles"));

        Assert.Equal("Charles the Coder", await names.FindAsync(id.ToString("D"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Unknown_agents_a_bad_id_and_no_store_give_null()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = Guid.NewGuid();

        Assert.Null(await new StoreBackedAgentDisplayNames(Overrides("x", "X"), new Store(id, "Charles")).FindAsync(Guid.NewGuid().ToString("D"), ct));
        Assert.Null(await new StoreBackedAgentDisplayNames(Overrides("x", "X"), new Store(id, "Charles")).FindAsync("not-a-guid", ct));
        Assert.Null(await new StoreBackedAgentDisplayNames(Overrides("x", "X"), null).FindAsync(id.ToString("D"), ct));
    }
}
