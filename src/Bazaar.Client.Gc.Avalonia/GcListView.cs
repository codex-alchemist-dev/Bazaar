using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Client.Gc;

/// <summary>
/// The GC list the GC pane shows while no chat is open: one row per group chat with its kind badge (<c>DM</c> or <c>group</c>), member count,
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
            ItemsSource = model.Items,
            ItemTemplate = new FuncDataTemplate<GcListItemViewModel>((item, _) => Row(item), false),
        };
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

        Content = new StackPanel
        {
            Spacing = 8,
            Children = { status, list },
        };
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

    /// <summary>One row: the title with its kind badge, and the detail line. Public so the row can be checked without a realized list.</summary>
    public static StackPanel Row(GcListItemViewModel item)
    {
        var title = new TextBlock
        {
            Text = item.Title,
            FontWeight = item.UnreadCount is > 0 ? FontWeight.Bold : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var badge = new TextBlock
        {
            Text = item.KindBadge,
            FontSize = 11,
            Opacity = 0.8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { title, badge },
        };
        var detail = new TextBlock { FontSize = 12, Opacity = 0.7, Text = Describe(item) };
        return new StackPanel { Spacing = 2, Children = { header, detail } };
    }
}
