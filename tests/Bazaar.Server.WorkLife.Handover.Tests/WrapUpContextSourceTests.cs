using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;

namespace Bazaar.Server.WorkLife.Handover.Tests;

public sealed class WrapUpContextSourceTests
{
    private static TurnContextRequest Request(params InboxItemRef[] refs) =>
        new(Guid.NewGuid(), Guid.NewGuid(), TurnRole.Actor, "wrap_up", [], InboxRefs: refs);

    [Fact]
    public async Task A_wrap_up_item_adds_the_instruction_with_the_open_cards_to_the_inbox_section()
    {
        var card = Cards.Make("Fix login", TaskState.InProgress);
        var source = new WrapUpContextSource(new FakeCards(card), new HandoverOptions());

        var items = await source.ReadAsync(Request(new InboxItemRef(InboxKind.WrapUp, "wrapup:abc", null, null)), CancellationToken.None);

        var item = Assert.Single(items);
        Assert.Equal(ContextSection.Inbox, item.Section);
        Assert.Equal("wrapup:abc", item.ItemId);
        Assert.Contains("Fix login", item.Text, StringComparison.Ordinal);
        Assert.Contains("push work in progress", item.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Other_inbox_kinds_add_nothing()
    {
        var source = new WrapUpContextSource(new FakeCards(), new HandoverOptions());

        Assert.Empty(await source.ReadAsync(Request(new InboxItemRef(InboxKind.Mention, null, null, null)), CancellationToken.None));
        Assert.Empty(await source.ReadAsync(Request(), CancellationToken.None));
    }
}
