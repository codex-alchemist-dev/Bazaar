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

        if (gc.List is not { } list)
        {
            return Body(gc.Chat, null, chats);
        }

        // Discord-style (doc 93, doc 41 section 4.9): the chat rail on the left stays put, the open conversation fills the rest.
        var conversation = new ContentControl
        {
            Content = Body(list.CurrentChat, list, chats),
            HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = global::Avalonia.Layout.VerticalAlignment.Stretch,
        };
        var rail = new Border { Child = new GcListView(list), BorderThickness = new global::Avalonia.Thickness(0, 0, 1, 0), Padding = new global::Avalonia.Thickness(0, 0, 8, 0) };
        Bazaar.Client.Motion.Avalonia.ThemeBinding.BindBrush(rail, Border.BorderBrushProperty, "color.border.default");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("240,*"), MinHeight = 480 };
        conversation.Margin = new global::Avalonia.Thickness(12, 0, 0, 0);
        Grid.SetColumn(conversation, 1);
        grid.Children.Add(rail);
        grid.Children.Add(conversation);

        EventHandler changed = (_, _) => conversation.Content = Body(list.CurrentChat, list, chats);
        list.ChatChanged += changed;
        grid.DetachedFromVisualTree += (_, _) => list.ChatChanged -= changed;
        return grid;
    }

    private static Control Body(IChatViewModel? chat, GcListViewModel? list, IChatViewFactory? chats)
    {
        if (chat is not null && chats is not null)
        {
            return chats.Create(chat);
        }

        if (list is not null)
        {
            return new TextBlock { Text = "Choose a chat from the list.", Opacity = 0.7, TextWrapping = TextWrapping.Wrap, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center };
        }

        return new TextBlock { Text = "No group chat is connected.", Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    }
}
