using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Bazaar.Client.SleepWake;

/// <summary>
/// The Sleep-wake sub-view body: one bordered row per service with its state as a word, the policy, the next wake and the wake count. When
/// the server says the viewer may force, a reason box and the Force wake and Sleep now buttons appear on the rows they apply to. Colours come
/// from theme tokens only.
/// </summary>
public static class SleepWakePaneView
{
    public static Control Create(SleepWakePaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        var content = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        var root = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var reasonText = string.Empty;

        void Rebuild()
        {
            content.Children.Clear();
            var refresh = new Button { Content = "Refresh", Name = "RefreshButton" };
            AutomationProperties.SetName(refresh, "Refresh sleep and wake");
            refresh.Click += async (_, _) => await pane.RefreshAsync();
            content.Children.Add(refresh);
            content.Children.Add(Text(pane.StatusText, "SleepWakeStatus"));
            if (pane.Note.Length > 0)
            {
                content.Children.Add(Text(pane.Note, "SleepWakeNote", secondary: true));
            }

            if (pane.CanForce)
            {
                var reason = new TextBox { Name = "ReasonBox", Text = reasonText, PlaceholderText = "Reason, recorded in the audit log" };
                AutomationProperties.SetName(reason, "Reason for forcing a wake or a sleep");
                reason.TextChanged += (_, _) => reasonText = reason.Text ?? string.Empty;
                content.Children.Add(reason);
            }

            var list = new StackPanel { Spacing = 6, Name = "SleepWakeList" };
            foreach (var row in pane.Rows)
            {
                var line = SleepWakePaneViewModel.Describe(row);
                var body = new StackPanel { Spacing = 2 };
                body.Children.Add(new TextBlock { Text = SleepWords.State(row.State), FontWeight = FontWeight.SemiBold, Name = "StateWord" });
                body.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Name = "SleepLine" });
                if (pane.CanForce && (row.CanForceWake || row.CanSleepNow))
                {
                    var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
                    if (row.CanForceWake)
                    {
                        buttons.Children.Add(Action("Force wake", $"ForceWake_{row.ServiceId}", $"Force wake {row.ServiceId}", () => pane.ForceWakeAsync(row, reasonText)));
                    }

                    if (row.CanSleepNow)
                    {
                        buttons.Children.Add(Action("Sleep now", $"SleepNow_{row.ServiceId}", $"Put {row.ServiceId} to sleep now", () => pane.SleepNowAsync(row, reasonText)));
                    }

                    body.Children.Add(buttons);
                }

                var border = new Border
                {
                    Name = $"Row_{row.ServiceId}",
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
            if (pane.State == SleepWakePaneState.NotLoaded)
            {
                await pane.RefreshAsync();
            }
        };
        root.DetachedFromVisualTree += (_, _) => pane.Changed -= OnChanged;
        return root;
    }

    private static Button Action(string text, string name, string accessible, Func<Task> run)
    {
        var button = new Button { Content = text, Name = name, Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetName(button, accessible);
        button.Click += async (_, _) => await run();
        return button;
    }

    private static TextBlock Text(string text, string name, bool secondary = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Name = name };
        if (secondary)
        {
            block.Foreground = Brush("Bazaar.brush.color.text.secondary");
        }

        AutomationProperties.SetName(block, text);
        return block;
    }

    private static IBrush Brush(string key)
    {
        var app = Application.Current;
        return app is not null && app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Transparent;
    }
}
