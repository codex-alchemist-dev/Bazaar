using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;

namespace Bazaar.Client.Gc.Tests;

/// <summary>The GC rail and the open conversation built apart, for a shell that gives each its own column (doc 100 section 2).</summary>
public sealed class GcPaneViewSplitTests
{
    private sealed class NamedChats : IChatViewFactory
    {
        public Control Create(IChatViewModel chat) => new TextBlock { Text = "chat:" + chat.GetHashCode() };
    }

    private static string? Shown(ContentControl conversation) =>
        conversation.Content is TextBlock text ? text.Text : null;

    [AvaloniaFact]
    public void The_rail_holds_the_gc_list()
    {
        var list = new GcListViewModel(_ => null, _ => null);

        var rail = GcPaneView.Rail(list);

        Assert.Single(rail.GetLogicalDescendants().OfType<GcListView>());
    }

    [AvaloniaFact]
    public void The_conversation_follows_the_chat_the_rail_opens()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        var conversation = GcPaneView.Conversation(list, new NamedChats());
        var window = new Window { Content = conversation };
        window.Show();
        Assert.Equal("Choose a chat from the list.", Shown(conversation));

        var chat = new FakeChatViewModel();
        list.SetCurrentChat(chat);

        Assert.Equal("chat:" + chat.GetHashCode(), Shown(conversation));
        window.Close();
    }

    [AvaloniaFact]
    public void After_being_moved_the_conversation_catches_up_and_keeps_following()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        var conversation = GcPaneView.Conversation(list, new NamedChats());
        var window = new Window { Content = conversation };
        window.Show();

        // A head moves its content under the window chrome: detached, a chat is chosen, then attached again.
        window.Content = null;
        var first = new FakeChatViewModel();
        list.SetCurrentChat(first);
        window.Content = conversation;
        Assert.Equal("chat:" + first.GetHashCode(), Shown(conversation));

        var second = new FakeChatViewModel();
        list.SetCurrentChat(second);
        Assert.Equal("chat:" + second.GetHashCode(), Shown(conversation));
        window.Close();
    }
}
