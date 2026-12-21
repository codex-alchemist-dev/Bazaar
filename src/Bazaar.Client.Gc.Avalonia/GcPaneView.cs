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
        // The rail's rows run flush to its hairline, so the selection bar sits on the pane's edge (doc 101 section 1.1: panes are flush).
        var rail = new Border { Child = new GcListView(list), BorderThickness = new global::Avalonia.Thickness(0, 0, 1, 0) };
        Bazaar.Client.Motion.Avalonia.ThemeBinding.BindBrush(rail, Border.BorderBrushProperty, "color.border.default");
        Bazaar.Client.Motion.Avalonia.ThemeBinding.BindBrush(rail, Border.BackgroundProperty, "color.background.surface");
        // 260 is the rail width of doc 100 section 2 until layout.sidebar.width.expanded resolves, as ShellColumns does; the token replaces it.
        rail.Width = 260;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), MinHeight = 480 };
        Bazaar.Client.Motion.Avalonia.ThemeBinding.BindLength(rail, "layout.sidebar.width.expanded", width => rail.Width = width);
        conversation.Margin = new global::Avalonia.Thickness(12, 0, 0, 0);
        Grid.SetColumn(conversation, 1);
        grid.Children.Add(rail);
        grid.Children.Add(conversation);
        return grid;
    }

    /// <summary>
    /// The GC rail on its own, for a shell column: the header and the list of chats, rows flush to the column's edges so the selection
    /// bar sits on the edge. Its keyboard selection is the model's <see cref="GcListViewModel.Selection"/>, which the head registers
    /// for the rail region.
    /// </summary>
    public static Control Rail(GcListViewModel list)
    {
        ArgumentNullException.ThrowIfNull(list);

        return new Border { Child = new GcListView(list) };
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
