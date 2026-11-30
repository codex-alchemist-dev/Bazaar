using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Bazaar.Client.Alerts;

/// <summary>Theme lookups for the alert views. Colours come from theme tokens only (one theme file drives every head); words always show too.</summary>
internal static class AlertBrushes
{
    private const string _borderToken = "Bazaar.brush.color.border.default";
    private const string _secondaryTextToken = "Bazaar.brush.color.text.secondary";

    /// <summary>The brush for a tier: its own token, then the fallbacks of <see cref="AlertTierTokens.Chain"/>, then transparent.</summary>
    internal static IBrush Tier(string themeToken, string tierKey) => First(AlertTierTokens.Chain(themeToken, tierKey));

    internal static IBrush Border() => First([_borderToken]);

    internal static IBrush Secondary() => First([_secondaryTextToken, AlertTierTokens.Fallback]);

    private static IBrush First(IReadOnlyList<string> keys)
    {
        var app = Application.Current;
        if (app is null)
        {
            return Brushes.Transparent;
        }

        foreach (var key in keys)
        {
            if (app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is IBrush brush)
            {
                return brush;
            }
        }

        return Brushes.Transparent;
    }
}

/// <summary>The tier badge: a swatch in the tier's theme colour beside the tier's name. The name is the carrier, the swatch only helps.</summary>
public static class AlertTierBadge
{
    /// <summary>Builds the badge for <paramref name="item"/>.</summary>
    public static Control Create(AlertItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Create(item.TierName, item.ThemeToken, item.TierKey);
    }

    /// <summary>Builds a badge for a tier by name and theme token.</summary>
    public static Control Create(string tierName, string themeToken, string tierKey)
    {
        var swatch = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(6),
            Background = AlertBrushes.Tier(themeToken, tierKey),
            VerticalAlignment = VerticalAlignment.Center,
            Name = "TierSwatch",
        };
        var word = new TextBlock { Text = tierName, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Name = "TierName" };
        var badge = new Border
        {
            Name = "TierBadge",
            BorderThickness = new Thickness(1),
            BorderBrush = AlertBrushes.Tier(themeToken, tierKey),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { swatch, word } },
        };
        AutomationProperties.SetName(badge, tierName);
        return badge;
    }
}

/// <summary>
/// The start-screen tile: the open-alert counts by tier. A head places it where it wants; <see cref="Create"/> returns null when there is
/// no summary (the server has no alerts module), so the tile is simply absent. The start-screen dashboard also carries the server's own
/// "Open alerts" section, which reaches every head with no client code.
/// </summary>
public static class AlertSummaryTile
{
    /// <summary>Builds the tile, or null when <paramref name="summary"/> is null.</summary>
    public static Control? Create(AlertSummary? summary)
    {
        if (summary is null)
        {
            return null;
        }

        var body = new StackPanel { Spacing = 6, Name = "AlertSummaryTile" };
        body.Children.Add(new TextBlock { Text = "Alerts", FontWeight = FontWeight.SemiBold });
        body.Children.Add(new TextBlock { Text = summary.Line, TextWrapping = TextWrapping.Wrap, Name = "AlertSummaryLine" });
        var counts = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var tier in summary.ByTier.Where(t => t.Count > 0))
        {
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 12, 0) };
            cell.Children.Add(AlertTierBadge.Create(tier.TierName, tier.ThemeToken, tier.TierKey));
            cell.Children.Add(new TextBlock { Text = tier.Count.ToString(CultureInfo.InvariantCulture), VerticalAlignment = VerticalAlignment.Center });
            counts.Children.Add(cell);
        }

        body.Children.Add(counts);
        var tile = new Border
        {
            Padding = new Thickness(12),
            BorderThickness = new Thickness(1),
            BorderBrush = AlertBrushes.Border(),
            CornerRadius = new CornerRadius(8),
            Child = body,
        };
        AutomationProperties.SetName(tile, summary.Line);
        return tile;
    }
}

/// <summary>
/// The Alerts pane body (docs/design/96 section 7): the summary, then one row per live alert, highest tier first, each with its tier badge,
/// its line built from the kind and the ids, its state in words and the controls the server says the caller may use.
/// </summary>
public static class AlertsPaneView
{
    /// <summary>Builds the view. It reads the list when it first appears, and redraws whenever the model changes.</summary>
    public static Control Create(AlertsPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        var content = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        var root = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        void Rebuild()
        {
            content.Children.Clear();
            content.Children.Add(Header(pane));
            if (AlertSummaryTile.Create(pane.Summary) is { } tile)
            {
                content.Children.Add(tile);
            }

            var status = new TextBlock { Text = pane.StatusText, TextWrapping = TextWrapping.Wrap, Name = "AlertsStatus" };
            AutomationProperties.SetName(status, pane.StatusText);
            content.Children.Add(status);
            if (pane.Note.Length > 0)
            {
                content.Children.Add(new TextBlock { Text = pane.Note, TextWrapping = TextWrapping.Wrap, Foreground = AlertBrushes.Secondary(), Name = "AlertsNote" });
            }

            var list = new StackPanel { Spacing = 6, Name = "AlertList" };
            foreach (var item in pane.Items)
            {
                list.Children.Add(Row(pane, item));
            }

            content.Children.Add(list);
        }

        void OnChanged(object? sender, EventArgs e)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Rebuild();
            }
            else
            {
                Dispatcher.UIThread.Post(Rebuild);
            }
        }

        Rebuild();
        root.AttachedToVisualTree += async (_, _) =>
        {
            pane.Changed += OnChanged;
            if (pane.State == AlertsPaneState.NotLoaded)
            {
                await pane.RefreshAsync();
            }
        };
        root.DetachedFromVisualTree += (_, _) => pane.Changed -= OnChanged;
        return root;
    }

    private static StackPanel Header(AlertsPaneViewModel pane)
    {
        var refresh = new Button { Content = "Refresh", Name = "RefreshButton" };
        AutomationProperties.SetName(refresh, "Refresh alerts");
        refresh.Click += async (_, _) => await pane.RefreshAsync();
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { refresh } };
        return header;
    }

    private static Border Row(AlertsPaneViewModel pane, AlertItem item)
    {
        var line = new TextBlock { Text = item.Line, TextWrapping = TextWrapping.Wrap, Name = "AlertLine" };
        var state = new TextBlock { Text = item.StateWord, Foreground = AlertBrushes.Secondary(), Name = "AlertState" };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { AlertTierBadge.Create(item), state } };

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        if (item.CanAcknowledge)
        {
            buttons.Children.Add(ActionButton("Acknowledge", $"Acknowledge_{item.Id:N}", item, () => pane.AcknowledgeAsync(item)));
        }

        if (item.CanSnooze)
        {
            foreach (var choice in pane.SnoozeChoices)
            {
                var length = choice;
                buttons.Children.Add(ActionButton($"Snooze {Describe(length)}", $"Snooze_{Describe(length).Replace(' ', '_')}_{item.Id:N}", item, () => pane.SnoozeAsync(item, length)));
            }
        }

        if (item.CanResolve)
        {
            buttons.Children.Add(ActionButton("Resolve", $"Resolve_{item.Id:N}", item, () => pane.ResolveAsync(item)));
        }

        var body = new StackPanel { Spacing = 4, Children = { top, line } };
        if (buttons.Children.Count > 0)
        {
            body.Children.Add(buttons);
        }

        var row = new Border
        {
            Name = $"AlertRow_{item.Id:N}",
            Padding = new Thickness(10),
            BorderThickness = new Thickness(1),
            BorderBrush = AlertBrushes.Border(),
            CornerRadius = new CornerRadius(6),
            Child = body,
        };
        AutomationProperties.SetName(row, item.Summary);
        return row;
    }

    private static Button ActionButton(string text, string name, AlertItem item, Func<Task> run)
    {
        var button = new Button { Content = text, Name = name, Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetName(button, $"{text}: {item.Summary}");
        button.Click += async (_, _) => await run();
        return button;
    }

    /// <summary>"1 h", "4 h", "30 min": the snooze length in the shortest honest words.</summary>
    internal static string Describe(TimeSpan length) =>
        length.TotalHours >= 1 && length.TotalMinutes % 60 == 0
            ? $"{(int)length.TotalHours} h"
            : $"{(int)Math.Max(1, Math.Round(length.TotalMinutes))} min";
}
