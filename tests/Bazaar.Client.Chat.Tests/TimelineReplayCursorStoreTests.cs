using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Chat.Tests;

public class TimelineReplayCursorStoreTests
{
    [Fact]
    public void A_restarted_chat_replays_from_zero_but_keeps_the_saved_cursor_for_unread_counts()
    {
        var saved = new InMemoryCursorStore();
        saved.Save(new StreamCursor("gc:a", 9, 4));

        var store = new TimelineReplayCursorStore(saved);
        Assert.Equal(new StreamCursor("gc:a", 0, 0), store.Load("gc:a"));

        store.Save(new StreamCursor("gc:a", 2, 1));
        Assert.Equal(new StreamCursor("gc:a", 2, 1), store.Load("gc:a"));
        Assert.Equal(new StreamCursor("gc:a", 9, 4), saved.Load("gc:a"));

        store.Save(new StreamCursor("gc:a", 12, 4));
        Assert.Equal(new StreamCursor("gc:a", 12, 4), saved.Load("gc:a"));
    }

    [Fact]
    public void Other_streams_pass_straight_through()
    {
        var saved = new InMemoryCursorStore();
        saved.Save(new StreamCursor("presence", 5, 0));
        Assert.Equal(new StreamCursor("presence", 5, 0), new TimelineReplayCursorStore(saved).Load("presence"));
    }
}
