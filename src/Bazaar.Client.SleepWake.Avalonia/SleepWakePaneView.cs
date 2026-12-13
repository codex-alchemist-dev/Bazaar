using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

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

        var content = Spaced(new StackPanel(), "space.sm");
        ThemeBinding.BindLength(content, "space.lg", inset => content.Margin = new Thickness(inset));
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

            var list = Spaced(new StackPanel { Name = "SleepWakeList" }, "space.sm");
            foreach (var row in pane.Rows)
            {
                var line = SleepWakePaneViewModel.Describe(row);
                var body = Spaced(new StackPanel(), "space.xs");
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

                var border = Card(body, $"Row_{row.ServiceId}");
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
        var button = new Button { Content = text, Name = name };
        ThemeBinding.BindLength(button, "space.sm", space => button.Margin = new Thickness(0, 0, space, 0));
        AutomationProperties.SetName(button, accessible);
        button.Click += async (_, _) => await run();
        return button;
    }

    private static TextBlock Text(string text, string name, bool secondary = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Name = name };
        if (secondary)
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
