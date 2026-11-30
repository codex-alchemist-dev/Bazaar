using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Client.Gc;

/// <summary>
/// The GC rail the GC pane shows beside the open chat: one row per group chat with its kind badge (<c>DM</c> or <c>group</c>), member count,
/// unread count and last activity. Choosing a row asks the model to open that chat.
/// </summary>
public sealed class GcListView : UserControl
{
    /// <param name="model">The list to show. Its rows and status are kept in step with the view.</param>
    public GcListView(GcListViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Text = model.Status };
        var list = new ListBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Avalonia.Media.Brushes.Transparent,
            ItemsSource = model.Items,
            ItemTemplate = new FuncDataTemplate<GcListItemViewModel>((item, _) => Row(item), false),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is GcListItemViewModel item)
            {
                model.Choose(item.GcId);
            }
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GcListViewModel.Status))
            {
                status.Text = model.Status;
            }
        };

        var stack = new DockPanel();
        DockPanel.SetDock(status, Dock.Top);
        stack.Children.Add(status);
        stack.Children.Add(list);
        Content = stack;
    }

    /// <summary>The text a row shows, for tests and for screen readers: title, kind, members, unread and last activity.</summary>
    public static string Describe(GcListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var parts = new List<string> { $"{item.MemberCount} members" };
        if (item.UnreadCount is { } unread) parts.Add($"{unread} unread");
        if (item.LastActivity is { } last) parts.Add(last.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
        return string.Join(", ", parts);
    }

    /// <summary>
    /// One rail row (doc 93, Discord-style GC rail): a round avatar of the chat's initials in a theme hue, the title (bold while unread)
    /// with its detail line under it, and an unread pill. Public so the row can be checked without a realized list.
    /// </summary>
    public static Grid Row(GcListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var avatar = new Bazaar.Client.Chat.ChatAvatar { Initials = Initials(item.Title), Hue = HueOf(item.GcId), VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = item.Title,
            FontWeight = item.UnreadCount is > 0 ? FontWeight.Bold : FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var badge = new TextBlock { Text = item.KindBadge, FontSize = 11, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
        var detailText = new TextBlock { FontSize = 12, Opacity = 0.7, Text = $"{item.MemberCount} members", TextTrimming = TextTrimming.CharacterEllipsis };
        var detail = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { badge, detailText } };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { title, detail } };
        Grid.SetColumn(text, 1);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Avalonia.Thickness(0, 4) };
        text.Margin = new Avalonia.Thickness(10, 0);
        row.Children.Add(avatar);
        row.Children.Add(text);
        if (item.UnreadCount is > 0 and var unread)
        {
            var pill = new Border
            {
                CornerRadius = new Avalonia.CornerRadius(9),
                MinWidth = 18,
                Height = 18,
                Padding = new Avalonia.Thickness(6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = unread > 99 ? "99+" : unread.ToString(CultureInfo.InvariantCulture), FontSize = 11, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            Bazaar.Client.Motion.Avalonia.ThemeBinding.BindBrush(pill, Border.BackgroundProperty, "color.accent.default");
            Bazaar.Client.Motion.Avalonia.ThemeBinding.BindBrush((TextBlock)pill.Child, TextBlock.ForegroundProperty, "color.background.base");
            Grid.SetColumn(pill, 2);
            row.Children.Add(pill);
        }

        return row;
    }

    /// <summary>Up to two initials from the title's words; "#" when it has none.</summary>
    public static string Initials(string title)
    {
        var letters = (title ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => w.FirstOrDefault(char.IsLetterOrDigit))
            .Where(c => c != default)
            .Take(2)
            .ToArray();
        return letters.Length == 0 ? "#" : new string(letters).ToUpperInvariant();
    }

    /// <summary>A stable hue index (0 to 11) from the chat id, so a chat keeps its colour.</summary>
    public static int HueOf(Guid gcId) => gcId.ToByteArray()[15] % 12;
}
