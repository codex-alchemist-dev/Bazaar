using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Watchdog;

/// <summary>
/// The Watchdog sub-view body: one bordered row per watched instance, worst first, each with the state as a word and a plain sentence. There
/// is no restart or kill control, because the watchdog only detects. Colours come from theme tokens only.
/// </summary>
public static class WatchdogPaneView
{
    public static Control Create(WatchdogPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        var content = Spaced(new StackPanel(), "space.sm");
        ThemeBinding.BindLength(content, "space.lg", inset => content.Margin = new Thickness(inset));
        var root = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        void Rebuild()
        {
            content.Children.Clear();
            var refresh = new Button { Content = "Refresh", Name = "RefreshButton" };
            AutomationProperties.SetName(refresh, "Refresh the watchdog");
            refresh.Click += async (_, _) => await pane.RefreshAsync();
            content.Children.Add(refresh);
            content.Children.Add(Text(pane.StatusText, "WatchdogStatus", danger: pane.IsStale || pane.State == WatchdogPaneState.Unreachable));
            if (pane.ReadingAge.Length > 0)
            {
                content.Children.Add(Text(pane.ReadingAge, "WatchdogAge", secondary: true));
            }

            var list = Spaced(new StackPanel { Name = "WatchdogList" }, "space.sm");
            foreach (var row in pane.Rows)
            {
                var line = WatchdogPaneViewModel.Describe(row);
                var head = Spaced(new StackPanel { Orientation = Orientation.Horizontal }, "space.sm");
                head.Children.Add(new TextBlock { Text = WatchdogWords.Word(row.Liveness), FontWeight = FontWeight.SemiBold, Name = "LivenessWord" });
                if (row.Critical)
                {
                    head.Children.Add(Colour(new TextBlock { Text = "Critical", FontWeight = FontWeight.SemiBold, Name = "CriticalTag" }, "color.text.danger"));
                }

                var body = Spaced(new StackPanel(), "space.xs");
                body.Children.Add(head);
                body.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Name = "WatchdogLine" });
                var border = Card(body, $"Row_{row.ServiceId}_{row.InstanceId}");
                AutomationProperties.SetName(border, line);
                list.Children.Add(border);
            }

            content.Children.Add(list);
            foreach (var mixed in pane.MixedVersions)
            {
                content.Children.Add(Text($"{mixed.Key} runs more than one version: {string.Join(", ", mixed.Value)}. That is normal during a hot swap.", "MixedVersions", secondary: true));
            }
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
            if (pane.State == WatchdogPaneState.NotLoaded)
            {
                await pane.RefreshAsync();
            }
        };
        root.DetachedFromVisualTree += (_, _) => pane.Changed -= OnChanged;
        return root;
    }

    private static TextBlock Text(string text, string name, bool secondary = false, bool danger = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Name = name };
        if (danger)
        {
            Colour(block, "color.text.danger");
        }
        else if (secondary)
        {
            Colour(block, "color.text.secondary");
        }

        AutomationProperties.SetName(block, text);
        return block;
    }

    // A raised card: the raised surface, a hairline, the card radius and the medium padding.
    private static Border Card(Control child, string name)
    {
        var card = new Border { Name = name, BorderThickness = new Thickness(1), Child = child };
        ThemeBinding.BindBrush(card, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(card, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(card, "radius.md");
        ThemeBinding.BindPadding(card, "space.md", "space.md");
        return card;
    }

    private static T Spaced<T>(T panel, string token)
        where T : StackPanel
    {
        ThemeBinding.BindLength(panel, token, space => panel.Spacing = space);
        return panel;
    }

    private static TextBlock Colour(TextBlock block, string token)
    {
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, token);
        return block;
    }
}
