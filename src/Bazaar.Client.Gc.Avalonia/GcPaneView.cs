using Avalonia.Controls;
using Avalonia.Media;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;

namespace Bazaar.Client.Gc;

/// <summary>
/// Builds the GC pane's body. With a chat open it shows the chat; with none it shows the GC list, and choosing a row swaps the list for that
/// chat in place. The chat view comes from the head's <see cref="IChatViewFactory"/>.
/// </summary>
internal static class GcPaneView
{
    internal static Control Create(GcPaneViewModel gc, IChatViewFactory? chats)
    {
        ArgumentNullException.ThrowIfNull(gc);

        var host = new ContentControl { Content = Body(gc.Chat, gc.List, chats) };
        if (gc.List is { } list)
        {
            EventHandler changed = (_, _) => host.Content = Body(list.CurrentChat, list, chats);
            list.ChatChanged += changed;
            host.DetachedFromVisualTree += (_, _) => list.ChatChanged -= changed;
        }

        return host;
    }

    private static Control Body(IChatViewModel? chat, GcListViewModel? list, IChatViewFactory? chats)
    {
        if (chat is not null && chats is not null)
        {
            // A fixed height gives the chat's message list a bounded area inside the stacked pane.
            return new Border { MinHeight = 480, Child = chats.Create(chat) };
        }

        if (list is not null && chat is null)
        {
            return new GcListView(list);
        }

        return new TextBlock { Text = "No group chat is connected.", Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    }
}
