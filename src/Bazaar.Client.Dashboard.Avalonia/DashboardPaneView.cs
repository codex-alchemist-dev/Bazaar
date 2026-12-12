using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Dashboard;

/// <summary>
/// The dashboard's body (doc 28 start screen, doc 93 "Apply to screens"): one tile per section, laid out side by side and wrapping as
/// the pane narrows. A tile names its section in a small label, then lists its items as rows, the label on the left and the figure on
/// the right so figures line up down the tile. A figure that is a whole number shows as a count badge that pops in and bumps as the
/// count rises (doc 93, "Unread badge and counts"), a zero as a muted "0"; any other value shows as plain text on the right.
/// </summary>
public static class DashboardPaneView
{
    /// <summary>The width of one section tile, so tiles line up in columns as they wrap.</summary>
    public const double TileWidth = 300;

    public static StackPanel Create(DashboardPaneViewModel dashboard)
    {
        var sections = new StackPanel();
        ThemeBinding.BindLength(sections, "space.md", gap => sections.Spacing = gap);
        var badges = new Dictionary<(string Section, string Label), CountBadge>();
        if (dashboard.Sections.Count == 0)
        {
            // Doc 28 start screen: say what will appear, and why it is empty, instead of drawing nothing.
            var empty = ThemeVisuals.Heading("Nothing since you were last here.");
            var hint = ThemeVisuals.Muted("Unread chats and mentions, decisions waiting for you, agents and the board, the team's work loop, and build health and usage appear here as the server reports them.");
            hint.MaxWidth = 520;
            hint.HorizontalAlignment = HorizontalAlignment.Left;
            sections.Children.Add(empty);
            sections.Children.Add(hint);
        }

        var tiles = new WrapPanel { Orientation = Orientation.Horizontal };
        ThemeBinding.BindLength(tiles, "space.md", gap =>
        {
            tiles.ItemSpacing = gap;
            tiles.LineSpacing = gap;
        });
        foreach (var section in dashboard.Sections)
        {
            var rows = new StackPanel();
            ThemeBinding.BindLength(rows, "space.sm", gap => rows.Spacing = gap);
            rows.Children.Add(ThemeVisuals.Label(section.Title));
            foreach (var item in section.Items)
            {
                if (item.Count is { } count)
                {
                    var badge = new CountBadge { Count = count, Name = BadgeName(section.Title, item.Label) };
                    badges[(section.Title, item.Label)] = badge;
                    rows.Children.Add(CountRow(item.Label, badge));
                }
                else
                {
                    rows.Children.Add(ValueRow(item.Label, item.Value));
                }
            }

            var tile = ThemeVisuals.Tile(rows);
            tile.Width = TileWidth;
            tiles.Children.Add(tile);
        }

        if (tiles.Children.Count > 0)
        {
            sections.Children.Add(tiles);
        }

        // Follows the view model while the panel is in a window, so a closed pane never stays subscribed.
        void OnChanged(object? sender, DashboardItemChanged e)
        {
            if (badges.TryGetValue((e.SectionTitle, e.Item.Label), out var badge) && e.Item.Count is { } count) badge.Count = count;
        }

        sections.AttachedToVisualTree += (_, _) => dashboard.ItemChanged += OnChanged;
        sections.DetachedFromVisualTree += (_, _) => dashboard.ItemChanged -= OnChanged;
        return sections;
    }

    /// <summary>The name of the muted "0" shown beside a count that is zero.</summary>
    public const string ZeroName = "Dashboard.Zero";

    /// <summary>The name of the badge control for an item, so tests and automation can find it.</summary>
    public static string BadgeName(string sectionTitle, string label) => $"Badge.{sectionTitle}.{label}";

    // One row: the label takes the space on the left, the figure sits at the right edge, so figures line up down a tile.
    private static Grid CountRow(string label, CountBadge badge)
    {
        var row = Row(label);
        badge.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(badge, 1);
        row.Children.Add(badge);
        if (badge.Count != 0)
        {
            return row;
        }

        // A zero count has no badge to show, so a muted "0" says the figure is there and is nothing (not a label with no value).
        // It goes away when the count rises.
        var zero = ThemeVisuals.Mute(new TextBlock { Name = ZeroName, Text = "0", VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right });
        Grid.SetColumn(zero, 1);
        badge.PropertyChanged += (_, e) =>
        {
            if (e.Property == CountBadge.CountProperty) zero.IsVisible = badge.Count == 0;
        };
        row.Children.Add(zero);
        return row;
    }

    // A figure that is not a count (a rate, a cost, a word) sits where a count would, in the primary text colour.
    private static Grid ValueRow(string label, string value)
    {
        var row = Row(label);
        var figure = new TextBlock { Text = value, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(figure, 1);
        row.Children.Add(figure);
        return row;
    }

    private static Grid Row(string label)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 28 };
        ThemeBinding.BindLength(row, "space.md", gap => row.ColumnSpacing = gap);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        return row;
    }
}
