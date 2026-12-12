using System.Text.Json;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Agents.Turns.Tools;

namespace Bazaar.RyuseiFuda.OwnCards.Tests;

public sealed class OwnCardsTests
{
    private static readonly Guid _agent = Guid.CreateVersion7();
    private static readonly DateTimeOffset _t0 = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);

    private sealed class FakeReader(params AgentCard[] all) : IAgentCardReader
    {
        public Task<IReadOnlyList<AgentCard>> ListOpenAsync(Guid agentId, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AgentCard>>(agentId == _agent ? [.. AgentCardsText.Order(all).Take(limit)] : []);
    }

    private static AgentCard Card(string title, TaskState state, int ageMinutes, long version = 1) =>
        new(Guid.CreateVersion7(), title, state, Guid.CreateVersion7(), Guid.CreateVersion7(), version, _t0.AddMinutes(-ageMinutes));

    private static TurnContextRequest Request(Guid agent) => new(agent, Guid.CreateVersion7(), TurnRole.Actor, "mention", []);

    private static ToolCallContext Call(Guid agent) => new(agent, Guid.CreateVersion7(), Guid.CreateVersion7(), 0, null);

    private static async Task<JsonElement> RunAsync(KanbanListMineTool tool, string json, Guid agent) =>
        JsonElement.Parse(await tool.ExecuteAsync(JsonElement.Parse(json), Call(agent), TestContext.Current.CancellationToken));

    [Fact]
    public void Order_puts_in_progress_first_then_review_ready_backlog_and_stalest_first()
    {
        var fresh = Card("fresh", TaskState.InProgress, 1);
        var stale = Card("stale", TaskState.InProgress, 90);
        var review = Card("review", TaskState.Review, 5);
        var ready = Card("ready", TaskState.Ready, 5);
        var backlog = Card("backlog", TaskState.Backlog, 500);
        var ordered = AgentCardsText.Order([backlog, ready, fresh, review, stale]).Select(c => c.Title).ToArray();
        Assert.Equal(["stale", "fresh", "review", "ready", "backlog"], ordered);
    }

    [Fact]
    public async Task Context_source_lists_cards_in_one_task_state_item_with_a_stable_version()
    {
        var reader = new FakeReader(Card("Fix login", TaskState.InProgress, 3, 7), Card("Docs", TaskState.Ready, 9, 2));
        var source = new OwnCardsContextSource(reader, new OwnCardsOptions());
        var first = Assert.Single(await source.ReadAsync(Request(_agent), TestContext.Current.CancellationToken));
        var second = Assert.Single(await source.ReadAsync(Request(_agent), TestContext.Current.CancellationToken));
        Assert.Equal(ContextSection.TaskState, first.Section);
        Assert.Equal(OwnCardsContextSource.ItemId, first.ItemId);
        Assert.Equal(first.Version, second.Version);
        Assert.Contains("\"Fix login\" (in_progress", first.Text, StringComparison.Ordinal);
        Assert.Contains("\"Docs\" (ready", first.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("and more", first.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Context_source_version_changes_when_a_card_version_changes()
    {
        var id = Guid.CreateVersion7();
        AgentCard At(long v) => new(id, "c", TaskState.Review, Guid.Empty, Guid.Empty, v, _t0);
        var a = Assert.Single(await new OwnCardsContextSource(new FakeReader(At(1)), new OwnCardsOptions()).ReadAsync(Request(_agent), TestContext.Current.CancellationToken));
        var b = Assert.Single(await new OwnCardsContextSource(new FakeReader(At(2)), new OwnCardsOptions()).ReadAsync(Request(_agent), TestContext.Current.CancellationToken));
        Assert.NotEqual(a.Version, b.Version);
    }

    [Fact]
    public async Task Context_source_caps_the_list_and_says_so()
    {
        var cards = Enumerable.Range(0, 5).Select(i => Card($"c{i}", TaskState.Ready, i)).ToArray();
        var source = new OwnCardsContextSource(new FakeReader(cards), new OwnCardsOptions { MaxCardsInContext = 3 });
        var item = Assert.Single(await source.ReadAsync(Request(_agent), TestContext.Current.CancellationToken));
        Assert.Equal(3, item.Text.Split('\n').Count(l => l.StartsWith("- ", StringComparison.Ordinal) && !l.Contains("and more", StringComparison.Ordinal)));
        Assert.Contains("and more", item.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Context_source_gives_nothing_for_an_agent_with_no_open_cards()
    {
        var source = new OwnCardsContextSource(new FakeReader(Card("x", TaskState.Ready, 1)), new OwnCardsOptions());
        Assert.Empty(await source.ReadAsync(Request(Guid.CreateVersion7()), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Tool_returns_the_callers_cards_in_order()
    {
        var tool = new KanbanListMineTool(new FakeReader(Card("a", TaskState.Ready, 1), Card("b", TaskState.InProgress, 1)), new OwnCardsOptions());
        var reply = await RunAsync(tool, "{}", _agent);
        Assert.True(reply.GetProperty("ok").GetBoolean());
        Assert.Equal(["b", "a"], reply.GetProperty("cards").EnumerateArray().Select(c => c.GetProperty("title").GetString()).ToArray());
        Assert.False(reply.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task Tool_never_shows_another_agents_cards()
    {
        var tool = new KanbanListMineTool(new FakeReader(Card("a", TaskState.Ready, 1)), new OwnCardsOptions());
        var reply = await RunAsync(tool, "{}", Guid.CreateVersion7());
        Assert.Empty(reply.GetProperty("cards").EnumerateArray());
    }

    [Fact]
    public async Task Tool_filters_by_state_and_limit_and_reports_truncation()
    {
        var tool = new KanbanListMineTool(
            new FakeReader(Card("r1", TaskState.Ready, 1), Card("r2", TaskState.Ready, 2), Card("p", TaskState.InProgress, 1)), new OwnCardsOptions());
        var ready = await RunAsync(tool, """{"state":"ready"}""", _agent);
        Assert.Equal(2, ready.GetProperty("cards").GetArrayLength());
        var one = await RunAsync(tool, """{"limit":1}""", _agent);
        Assert.Equal(1, one.GetProperty("cards").GetArrayLength());
        Assert.True(one.GetProperty("truncated").GetBoolean());
    }

    [Theory]
    [InlineData("""{"state":"done"}""")]
    [InlineData("""{"state":7}""")]
    [InlineData("""{"limit":0}""")]
    [InlineData("""{"limit":51}""")]
    [InlineData("""{"limit":"x"}""")]
    [InlineData("[]")]
    public async Task Tool_refuses_bad_arguments(string json)
    {
        var tool = new KanbanListMineTool(new FakeReader(), new OwnCardsOptions());
        var reply = await RunAsync(tool, json, _agent);
        Assert.False(reply.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_arguments", reply.GetProperty("status").GetString());
    }
}
