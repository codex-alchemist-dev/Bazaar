using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Observatory;

/// <summary>
/// The Observatory pane body (docs/design/23, Client views): a refresh button, the status line, one block per server section with a row per
/// figure, and the estimate note. Colours come from theme tokens only; every figure is also words.
/// </summary>
public static class ObservatoryPaneView
{
    /// <summary>Builds the view. It reads the card when it first appears, and redraws whenever the model changes.</summary>
    public static Control Create(ObservatoryPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        var content = Spaced(new StackPanel(), "space.md");
        ThemeBinding.BindLength(content, "space.lg", inset => content.Margin = new Thickness(inset));
        var root = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        void Rebuild()
        {
            content.Children.Clear();
            var refresh = new Button { Content = "Refresh", Name = "RefreshButton" };
            AutomationProperties.SetName(refresh, "Refresh Observatory");
            refresh.Click += async (_, _) => await pane.RefreshAsync();
            content.Children.Add(refresh);

            var status = new TextBlock { Text = pane.StatusText, TextWrapping = TextWrapping.Wrap, Name = "ObservatoryStatus" };
            AutomationProperties.SetName(status, pane.StatusText);
            content.Children.Add(status);

            foreach (var section in pane.Sections)
            {
                content.Children.Add(Section(section));
            }

            if (pane.State == ObservatoryPaneState.Available)
            {
                content.Children.Add(Secondary(new TextBlock
                {
                    Text = ObservatoryPaneViewModel.CostNote,
                    TextWrapping = TextWrapping.Wrap,
                    Name = "ObservatoryCostNote",
                }));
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
            if (pane.State == ObservatoryPaneState.NotLoaded)
            {
                await pane.RefreshAsync();
            }
        };
        root.DetachedFromVisualTree += (_, _) => pane.Changed -= OnChanged;
        return root;
    }

    private static Border Section(ObservatorySectionView section)
    {
        var body = Spaced(new StackPanel { Name = "Section_" + Slug(section.Title) }, "space.xs");
        body.Children.Add(new TextBlock { Text = section.Title, FontWeight = FontWeight.SemiBold, Name = "SectionTitle" });
        if (section.Rows.Count == 0)
        {
            body.Children.Add(Secondary(new TextBlock { Text = "Nothing to show." }));
        }

        foreach (var row in section.Rows)
        {
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Name = "Row" };
            var label = new TextBlock { Text = row.Label, TextWrapping = TextWrapping.Wrap };
            var value = new TextBlock { Text = row.Value, HorizontalAlignment = HorizontalAlignment.Right };
            ThemeBinding.BindLength(value, "space.md", space => value.Margin = new Thickness(space, 0, 0, 0));
            Grid.SetColumn(value, 1);
            line.Children.Add(label);
            line.Children.Add(value);
            AutomationProperties.SetName(line, $"{row.Label}: {row.Value}");
            body.Children.Add(line);
        }

        // A raised card with a hairline, not a text-coloured outline: the border is structure, so it stays quiet.
        var card = new Border { BorderThickness = new Thickness(1), Child = body };
        ThemeBinding.BindBrush(card, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(card, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(card, "radius.md");
        ThemeBinding.BindPadding(card, "space.md", "space.md");
        return card;
    }

    private static string Slug(string title) => new string(title.Where(char.IsLetterOrDigit).ToArray());

    private static TextBlock Secondary(TextBlock block)
    {
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, "color.text.secondary");
        return block;
    }

    private static T Spaced<T>(T panel, string token)
        where T : StackPanel
    {
        ThemeBinding.BindLength(panel, token, space => panel.Spacing = space);
        return panel;
    }
}
