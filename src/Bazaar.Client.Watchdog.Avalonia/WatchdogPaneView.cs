using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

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

        var content = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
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

            var list = new StackPanel { Spacing = 6, Name = "WatchdogList" };
            foreach (var row in pane.Rows)
            {
                var line = WatchdogPaneViewModel.Describe(row);
                var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                head.Children.Add(new TextBlock { Text = WatchdogWords.Word(row.Liveness), FontWeight = FontWeight.SemiBold, Name = "LivenessWord" });
                if (row.Critical)
                {
                    head.Children.Add(new TextBlock { Text = "Critical", Name = "CriticalTag" });
                }

                var body = new StackPanel { Spacing = 2 };
                body.Children.Add(head);
                body.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Name = "WatchdogLine" });
                var border = new Border
                {
                    Name = $"Row_{row.ServiceId}_{row.InstanceId}",
                    Padding = new Thickness(10),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Brush("Bazaar.brush.color.border.default"),
                    CornerRadius = new CornerRadius(6),
                    Child = body,
                };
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
            block.Foreground = Brush("Bazaar.brush.color.text.danger", "Bazaar.brush.color.text.secondary");
        }
        else if (secondary)
        {
            block.Foreground = Brush("Bazaar.brush.color.text.secondary");
        }

        AutomationProperties.SetName(block, text);
        return block;
    }

    private static IBrush Brush(params string[] keys)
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
