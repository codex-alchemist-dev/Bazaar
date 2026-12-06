using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Read;

namespace Bazaar.Server.Tests.Gc.Wire;

/// <summary>The author badge source (doc 02, wire 1.1): owner and human by kind, agents from the agent row, unknown stays unbadged.</summary>
public sealed class AgentGcAuthorBadgeSourceTests
{
    private static readonly Guid _owner = Guid.CreateVersion7();
    private static readonly Guid _human = Guid.CreateVersion7();
    private static readonly Guid _agent = Guid.CreateVersion7();

    [Fact]
    public async Task Without_an_agent_store_agents_stay_unbadged_but_owner_and_human_are_marked()
    {
        var badges = await new AgentGcAuthorBadgeSource(null).GetBadgesAsync(
            [new GcBadgeAuthor(_owner, "owner"), new GcBadgeAuthor(_human, "human"), new GcBadgeAuthor(_agent, "agent"), new GcBadgeAuthor(Guid.NewGuid(), "system")],
            TestContext.Current.CancellationToken);

        Assert.Equal(2, badges.Count);
        Assert.Equal(new GcAuthorBadge("owner", null), badges[_owner]);
        Assert.Equal(new GcAuthorBadge("human", null), badges[_human]);
    }

    [Fact]
    public async Task An_agent_gets_the_name_role_and_model_of_its_row_and_an_unknown_agent_gets_nothing()
    {
        var unset = Guid.CreateVersion7();
        var source = new AgentGcAuthorBadgeSource(new FakeAgents(new Dictionary<Guid, AgentListing>
        {
            [_agent] = new(_agent, "Charles", "Lead developer", "Haiku 5.5"),
            [unset] = new(unset, "Bare"),
        }));

        var badges = await source.GetBadgesAsync(
            [new GcBadgeAuthor(_agent, "agent"), new GcBadgeAuthor(_agent, "agent"), new GcBadgeAuthor(unset, "agent"), new GcBadgeAuthor(Guid.NewGuid(), "agent")],
            TestContext.Current.CancellationToken);

        Assert.Equal(2, badges.Count);
        Assert.Equal(new GcAuthorBadge("Lead developer", "Haiku 5.5", "Charles"), badges[_agent]);
        Assert.Equal(new GcAuthorBadge(null, null, "Bare"), badges[unset]);
    }

    [Fact]
    public async Task A_human_never_carries_a_model_even_when_an_agent_row_shares_the_id()
    {
        var source = new AgentGcAuthorBadgeSource(new FakeAgents(new Dictionary<Guid, AgentListing> { [_human] = new(_human, "X", "Boss", "Opus") }));

        var badges = await source.GetBadgesAsync([new GcBadgeAuthor(_human, "human")], TestContext.Current.CancellationToken);

        Assert.Equal(new GcAuthorBadge("human", null), badges[_human]);
    }
}
