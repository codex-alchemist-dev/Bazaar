using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Bazaar.Client.Observatory;

/// <summary>
/// The Observatory pane body (docs/design/23, Client views): a refresh button, the status line, one block per server section with a row per
/// figure, and the estimate note. Colours come from theme tokens only; every figure is also words.
/// </summary>
public static class ObservatoryPaneView
{
    private const string _secondaryTextToken = "Bazaar.brush.color.text.secondary";

    /// <summary>Builds the view. It reads the card when it first appears, and redraws whenever the model changes.</summary>
    public static Control Create(ObservatoryPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        var content = new StackPanel { Spacing = 10, Margin = new Thickness(16) };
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
                content.Children.Add(new TextBlock
                {
                    Text = ObservatoryPaneViewModel.CostNote,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Secondary(),
                    Name = "ObservatoryCostNote",
                });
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
        var body = new StackPanel { Spacing = 4, Name = "Section_" + Slug(section.Title) };
        body.Children.Add(new TextBlock { Text = section.Title, FontWeight = FontWeight.SemiBold, Name = "SectionTitle" });
        if (section.Rows.Count == 0)
        {
            body.Children.Add(new TextBlock { Text = "Nothing to show.", Foreground = Secondary() });
        }

        foreach (var row in section.Rows)
        {
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Name = "Row" };
            var label = new TextBlock { Text = row.Label, TextWrapping = TextWrapping.Wrap };
            var value = new TextBlock { Text = row.Value, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 0, 0) };
            Grid.SetColumn(value, 1);
            line.Children.Add(label);
            line.Children.Add(value);
            AutomationProperties.SetName(line, $"{row.Label}: {row.Value}");
            body.Children.Add(line);
        }

        return new Border { Padding = new Thickness(12), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), BorderBrush = Secondary(), Child = body };
    }

    private static string Slug(string title) => new string(title.Where(char.IsLetterOrDigit).ToArray());

    private static IBrush Secondary()
    {
        var app = Application.Current;
        return app is not null && app.TryGetResource(_secondaryTextToken, app.ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;
    }
}
