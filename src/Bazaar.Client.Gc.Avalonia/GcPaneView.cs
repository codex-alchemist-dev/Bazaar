using Avalonia.Controls;
using Avalonia.Media;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;

namespace Bazaar.Client.Gc;

/// <summary>
/// Builds the GC pane's body. With a chat open it shows the chat; with none it shows the GC list, and choosing a row swaps the list for that
/// chat in place. The chat view comes from the head's <see cref="IChatViewFactory"/>. A desktop shell that gives the rail its own column
/// (doc 100 section 2) builds the two halves apart with <see cref="Rail"/> and <see cref="Conversation"/>.
/// </summary>
public static class GcPaneView
{
    internal static Control Create(GcPaneViewModel gc, IChatViewFactory? chats)
    {
        ArgumentNullException.ThrowIfNull(gc);

        if (gc.List is not { } list)
        {
            return Body(gc.Chat, null, chats);
        }

        // Discord-style (doc 93, doc 41 section 4.9): the chat rail on the left stays put, the open conversation fills the rest.
        var conversation = Conversation(list, chats);
        var rail = new Border { Child = new GcListView(list), BorderThickness = new global::Avalonia.Thickness(0, 0, 1, 0), Padding = new global::Avalonia.Thickness(0, 0, 8, 0) };
        Bazaar.Client.Motion.Avalonia.ThemeBinding.BindBrush(rail, Border.BorderBrushProperty, "color.border.default");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("240,*"), MinHeight = 480 };
        conversation.Margin = new global::Avalonia.Thickness(12, 0, 0, 0);
        Grid.SetColumn(conversation, 1);
        grid.Children.Add(rail);
        grid.Children.Add(conversation);
        return grid;
    }

    /// <summary>The GC rail on its own, for a shell column: the list of chats, inset by the small spacing step.</summary>
    public static Control Rail(GcListViewModel list)
    {
        ArgumentNullException.ThrowIfNull(list);

        var rail = new Border { Child = new GcListView(list) };
        Bazaar.Client.Motion.Avalonia.ThemeBinding.BindLength(rail, "space.sm", pad => rail.Padding = new global::Avalonia.Thickness(pad));
        return rail;
    }

    /// <summary>
    /// The open conversation on its own, for a shell column: the chat the list has open, or a line asking the person to choose one. It
    /// follows the list, so choosing a row in the rail swaps the chat here.
    /// </summary>
    public static ContentControl Conversation(GcListViewModel list, IChatViewFactory? chats)
    {
        ArgumentNullException.ThrowIfNull(list);

        IChatViewModel? shown = list.CurrentChat;
        var conversation = new ContentControl
        {
            Content = Body(shown, list, chats),
            HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = global::Avalonia.Layout.VerticalAlignment.Stretch,
        };
        void Show()
        {
            shown = list.CurrentChat;
            conversation.Content = Body(shown, list, chats);
        }

        EventHandler changed = (_, _) => Show();
        list.ChatChanged += changed;
        // A head moves its content under the window chrome after building it, which detaches and re-attaches this view: follow the
        // list again then, and catch up on a chat chosen meanwhile.
        conversation.DetachedFromVisualTree += (_, _) => list.ChatChanged -= changed;
        conversation.AttachedToVisualTree += (_, _) =>
        {
            list.ChatChanged -= changed;
            list.ChatChanged += changed;
            if (!ReferenceEquals(shown, list.CurrentChat))
            {
                Show();
            }
        };
        return conversation;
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
