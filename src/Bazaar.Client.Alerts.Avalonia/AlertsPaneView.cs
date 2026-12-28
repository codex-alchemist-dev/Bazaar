using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Alerts;

/// <summary>
/// Theme bindings for the alert views. Colours, sizes and spacing come from theme tokens only (one theme file drives every head) and
/// follow a live theme switch; words always show too.
/// </summary>
internal static class AlertVisuals
{
    private const string _secondaryText = "color.text.secondary";

    /// <summary>Binds <paramref name="property"/> to a tier's brush: its own token, then the fallbacks of <see cref="AlertTierTokens.Chain"/>.</summary>
    internal static void Tier(Control control, AvaloniaProperty<IBrush?> property, string themeToken, string tierKey) =>
        BindFirst(control, property, AlertTierTokens.Chain(themeToken, tierKey));

    /// <summary>Puts <paramref name="block"/> in the secondary text colour.</summary>
    internal static TextBlock Secondary(TextBlock block)
    {
        BindFirst(block, TextBlock.ForegroundProperty, ["Bazaar.brush." + _secondaryText, AlertTierTokens.Fallback]);
        return block;
    }

    /// <summary>A raised card: the raised surface, a hairline, the card radius and the given padding token.</summary>
    internal static Border Card(Control child, string paddingToken, string name)
    {
        var card = new Border { Name = name, BorderThickness = new Thickness(1), Child = child };
        ThemeBinding.BindBrush(card, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(card, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(card, "radius.md");
        ThemeBinding.BindPadding(card, paddingToken, paddingToken);
        return card;
    }

    /// <summary>Rounds <paramref name="border"/> fully (half its height), the shape of avatars, pills and dots.</summary>
    internal static Border Pill(Border border)
    {
        border.SizeChanged += (_, e) => border.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
        return border;
    }

    /// <summary>Binds a panel's spacing to a spacing token.</summary>
    internal static T Spaced<T>(T panel, string token)
        where T : StackPanel
    {
        ThemeBinding.BindLength(panel, token, space => panel.Spacing = space);
        return panel;
    }

    // Sets the property to the first key the theme defines, and clears it (so it inherits) when none is defined. Re-evaluated whenever
    // any of the keys changes, so a theme switch recolours the control live.
    private static void BindFirst(Control control, AvaloniaProperty<IBrush?> property, IReadOnlyList<string> keys)
    {
        var values = new object?[keys.Count];
        void Apply()
        {
            foreach (var value in values)
            {
                if (value is IBrush brush)
                {
                    control.SetValue(property, brush);
                    return;
                }
            }

            control.ClearValue(property);
        }

        for (var i = 0; i < keys.Count; i++)
        {
            var index = i;
            control.GetResourceObservable(keys[i]).Subscribe(new Observer(value =>
            {
                values[index] = value;
                Apply();
            }));
        }
    }

    private sealed class Observer(Action<object?> next) : IObserver<object?>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(object? value) => next(value);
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
        var swatch = AlertVisuals.Pill(new Border { VerticalAlignment = VerticalAlignment.Center, Name = "TierSwatch" });
        ThemeBinding.BindLength(swatch, "space.sm", size =>
        {
            swatch.Width = size;
            swatch.Height = size;
        });
        AlertVisuals.Tier(swatch, Border.BackgroundProperty, themeToken, tierKey);
        var word = new TextBlock { Text = tierName, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Name = "TierName" };
        ThemeBinding.BindLength(word, "font.size.label", size => word.FontSize = size);
        var badge = AlertVisuals.Pill(new Border
        {
            Name = "TierBadge",
            BorderThickness = new Thickness(1),
            Child = AlertVisuals.Spaced(new StackPanel { Orientation = Orientation.Horizontal, Children = { swatch, word } }, "space.xs"),
        });
        AlertVisuals.Tier(badge, Border.BorderBrushProperty, themeToken, tierKey);
        ThemeBinding.BindPadding(badge, "space.sm", "space.xs");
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

        var body = AlertVisuals.Spaced(new StackPanel { Name = "AlertSummaryTile" }, "space.sm");
        body.Children.Add(new TextBlock { Text = "Alerts", FontWeight = FontWeight.SemiBold });
        body.Children.Add(new TextBlock { Text = summary.Line, TextWrapping = TextWrapping.Wrap, Name = "AlertSummaryLine" });
        var counts = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var tier in summary.ByTier.Where(t => t.Count > 0))
        {
            // The count is a small figure beside its tier word, not a big number (doc 101 section 1.1).
            var cell = AlertVisuals.Spaced(new StackPanel { Orientation = Orientation.Horizontal }, "space.xs");
            ThemeBinding.BindLength(cell, "space.md", space => cell.Margin = new Thickness(0, 0, space, 0));
            cell.Children.Add(AlertTierBadge.Create(tier.TierName, tier.ThemeToken, tier.TierKey));
            cell.Children.Add(AlertVisuals.Secondary(new TextBlock { Text = tier.Count.ToString(CultureInfo.InvariantCulture), VerticalAlignment = VerticalAlignment.Center }));
            counts.Children.Add(cell);
        }

        body.Children.Add(counts);
        var tile = AlertVisuals.Card(body, "space.md", "AlertSummaryCard");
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

        var content = AlertVisuals.Spaced(new StackPanel(), "space.sm");
        ThemeBinding.BindLength(content, "space.lg", inset => content.Margin = new Thickness(inset));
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
                content.Children.Add(AlertVisuals.Secondary(new TextBlock { Text = pane.Note, TextWrapping = TextWrapping.Wrap, Name = "AlertsNote" }));
            }

            var list = AlertVisuals.Spaced(new StackPanel { Name = "AlertList" }, "space.sm");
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
        var header = AlertVisuals.Spaced(new StackPanel { Orientation = Orientation.Horizontal, Children = { refresh } }, "space.md");
        return header;
    }

    private static Border Row(AlertsPaneViewModel pane, AlertItem item)
    {
        var line = new TextBlock { Text = item.Line, TextWrapping = TextWrapping.Wrap, Name = "AlertLine" };
        var state = AlertVisuals.Secondary(new TextBlock { Text = item.StateWord, VerticalAlignment = VerticalAlignment.Center, Name = "AlertState" });
        var top = AlertVisuals.Spaced(new StackPanel { Orientation = Orientation.Horizontal, Children = { AlertTierBadge.Create(item), state } }, "space.sm");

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

        var body = AlertVisuals.Spaced(new StackPanel { Children = { top, line } }, "space.sm");
        if (buttons.Children.Count > 0)
        {
            body.Children.Add(buttons);
        }

        var row = AlertVisuals.Card(body, "space.md", $"AlertRow_{item.Id:N}");
        AutomationProperties.SetName(row, item.Summary);
        return row;
    }

    private static Button ActionButton(string text, string name, AlertItem item, Func<Task> run)
    {
        var button = new Button { Content = text, Name = name };
        ThemeBinding.BindLength(button, "space.sm", space => button.Margin = new Thickness(0, 0, space, 0));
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
