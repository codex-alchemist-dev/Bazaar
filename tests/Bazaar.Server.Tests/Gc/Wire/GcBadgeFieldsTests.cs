using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;

namespace Bazaar.Server.Tests.Gc.Wire;

/// <summary>Wire 1.1 badge fields (doc 02): the stream source fills role, model and cost from their sources, and leaves them null without one.</summary>
public sealed class GcBadgeFieldsTests(GcDb db) : IClassFixture<GcDb>
{
    private static readonly Guid _owner = Guid.CreateVersion7();
    private static readonly Guid _human = Guid.CreateVersion7();
    private static readonly Guid _agent = Guid.CreateVersion7();
    private static readonly Guid _bareAgent = Guid.CreateVersion7();

    private static MessageBody Body(string text) => new(Encoding.UTF8.GetBytes(text), PlaintextGcBodyCodec.PlaintextKeyId);

    private static AgentGcAuthorBadgeSource Badges() => new(new FakeAgents(new Dictionary<Guid, AgentListing>
    {
        [_agent] = new(_agent, "Charles", "Lead developer", "Haiku 5.5"),
        [_bareAgent] = new(_bareAgent, "Bare"),
    }));

    private async Task<Guid> SeedAsync()
    {
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        var ct = TestContext.Current.CancellationToken;
        await writer.AppendAsync(new AppendRequest(gc, GcEventKinds.Message, AuthorKind.Owner, _owner, SourceTrust.Owner, "o-1") { Message = Body("from owner") }, ct);
        await writer.AppendAsync(new AppendRequest(gc, GcEventKinds.Message, AuthorKind.Human, _human, SourceTrust.MemberHuman, "h-1") { Message = Body("from human") }, ct);
        await writer.AppendAsync(new AppendRequest(gc, GcEventKinds.Message, AuthorKind.Agent, _agent, SourceTrust.Agent, "a-1") { Message = Body("from agent") }, ct);
        await writer.AppendAsync(new AppendRequest(gc, GcEventKinds.Message, AuthorKind.Agent, _bareAgent, SourceTrust.Agent, "b-1") { Message = Body("from bare agent") }, ct);
        return gc;
    }

    [Fact]
    public async Task Without_sources_every_badge_field_is_null()
    {
        GcTestSkip.WithoutDatabase();
        var gc = await SeedAsync();

        var items = await new PgGcStreamSource(db.DataSource, new PlaintextGcBodyCodec()).ReadTailAsync(gc, 10, TestContext.Current.CancellationToken);

        Assert.Equal(4, items.Count);
        Assert.All(items, m => Assert.Equal((null, null, null, null), (m.AuthorRole, m.AuthorModel, m.CostAmount, m.CostUnit)));
    }

    [Fact]
    public async Task Role_and_model_come_from_the_agent_row_and_non_agents_get_a_kind_role_only()
    {
        GcTestSkip.WithoutDatabase();
        var gc = await SeedAsync();

        var items = await new PgGcStreamSource(db.DataSource, new PlaintextGcBodyCodec(), Badges())
            .ReadTailAsync(gc, 10, TestContext.Current.CancellationToken);

        var byText = items.ToDictionary(m => m.Text);
        Assert.Equal(("owner", null), (byText["from owner"].AuthorRole, byText["from owner"].AuthorModel));
        Assert.Equal(("human", null), (byText["from human"].AuthorRole, byText["from human"].AuthorModel));
        Assert.Equal(("Lead developer", "Haiku 5.5"), (byText["from agent"].AuthorRole, byText["from agent"].AuthorModel));
        Assert.Equal((null, null), (byText["from bare agent"].AuthorRole, byText["from bare agent"].AuthorModel));
        Assert.All(items, m => Assert.Null(m.CostAmount));
    }

    [Fact]
    public async Task History_pages_and_incremental_reads_carry_the_same_fields()
    {
        GcTestSkip.WithoutDatabase();
        var gc = await SeedAsync();
        var source = new PgGcStreamSource(db.DataSource, new PlaintextGcBodyCodec(), Badges());
        var ct = TestContext.Current.CancellationToken;

        var page = await source.ReadHistoryAsync(gc, before: 100, limit: 10, ct);
        var read = await source.ReadAsync(gc, after: 0, editAfter: 0, afterEv: 0, limit: 10, ct);

        Assert.Contains(page.Items, m => m.AuthorModel == "Haiku 5.5");
        Assert.Contains(read, m => m.AuthorModel == "Haiku 5.5");
    }

    [Fact]
    public async Task Cost_is_filled_only_for_messages_the_cost_source_knows()
    {
        GcTestSkip.WithoutDatabase();
        var gc = await SeedAsync();
        var plain = new PgGcStreamSource(db.DataSource, new PlaintextGcBodyCodec());
        var agentMessage = (await plain.ReadTailAsync(gc, 10, TestContext.Current.CancellationToken)).Single(m => m.Text == "from agent");

        var costs = new FakeCosts(new Dictionary<Guid, GcMessageCost> { [agentMessage.MessageId] = new(0.0042m, "usd") });
        var items = await new PgGcStreamSource(db.DataSource, new PlaintextGcBodyCodec(), null, costs)
            .ReadTailAsync(gc, 10, TestContext.Current.CancellationToken);

        Assert.Equal(gc, costs.AskedGc);
        var priced = Assert.Single(items, m => m.CostAmount is not null);
        Assert.Equal(("from agent", 0.0042m, "usd"), (priced.Text, priced.CostAmount, priced.CostUnit));
        Assert.All(items.Where(m => m.Text != "from agent"), m => Assert.Equal((null, null), (m.CostAmount, m.CostUnit)));
    }

    private sealed class FakeCosts(Dictionary<Guid, GcMessageCost> costs) : IGcMessageCostSource
    {
        public Guid AskedGc { get; private set; }

        public ValueTask<IReadOnlyDictionary<Guid, GcMessageCost>> GetCostsAsync(Guid gcId, IReadOnlyCollection<Guid> messageIds, CancellationToken ct)
        {
            AskedGc = gcId;
            return ValueTask.FromResult<IReadOnlyDictionary<Guid, GcMessageCost>>(costs);
        }
    }
}

internal sealed class FakeAgents(Dictionary<Guid, AgentListing> listings) : IAgentStore
{
    public Task<AgentListing?> GetListingAsync(Guid agentId, CancellationToken ct = default) =>
        Task.FromResult(listings.GetValueOrDefault(agentId));

    public Task<IReadOnlyList<AgentListing>> ListActiveAgentsAsync(CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Guid> CreateAsync(string name, Guid? soulVersionId = null, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct = default) => throw new NotSupportedException();

    public Task<AgentRecord?> GetAsync(Guid agentId, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<bool> SetStateAsync(Guid agentId, AgentState fromState, AgentState toState, CancellationToken ct = default) => throw new NotSupportedException();
}
