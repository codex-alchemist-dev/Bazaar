using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Health.Panes;

/// <summary>
/// The pane bodies of the health and analytics panes. Each pane module registers its body with the pane registry. Colours, sizes and
/// spacing come from theme tokens (doc 101 section 1.1): a project is a raised card whose status is a state pill (word plus colour),
/// dates and gaps sit in the secondary colours, and group names are small labels.
/// </summary>
internal static class HealthPaneViews
{
    internal static StackPanel Health(HealthPaneViewModel health)
    {
        var body = Stack("space.sm");
        if (health.Projects.Count == 0)
        {
            body.Children.Add(ThemeVisuals.Muted("No projects reported."));
            return body;
        }

        foreach (var project in health.Projects)
        {
            var card = Stack("space.xs");
            var head = Row("space.sm");
            head.Children.Add(new TextBlock { Text = project.ProjectId, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(ThemeVisuals.Pill(project.StatusLabel, StatusPair(project.Status)));
            var asOf = Small("as of " + project.AsOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "color.text.muted");
            asOf.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(asOf);
            card.Children.Add(head);
            foreach (var reason in project.Reasons)
            {
                card.Children.Add(new TextBlock { Text = $"{reason.Kind}: {reason.Message}", TextWrapping = TextWrapping.Wrap });
            }

            // The card speaks the whole status line, so a screen reader hears "ryusei: No data as of 2026-11-17".
            body.Children.Add(Card(card, $"{project.ProjectId}: {project.Line}"));
        }

        return body;
    }

    internal static StackPanel Analytics(AnalyticsPaneViewModel analytics)
    {
        var body = Stack("space.md");
        body.Children.Add(Small($"{analytics.ProjectId}, the last {analytics.WindowDays.ToString(CultureInfo.InvariantCulture)} days", "color.text.secondary"));

        if (analytics.Series.Count == 0)
        {
            body.Children.Add(ThemeVisuals.Muted("No trend data yet."));
        }

        foreach (var series in analytics.Series)
        {
            var group = Stack("space.xs");
            group.Children.Add(ThemeVisuals.Label($"{series.Metric} ({series.Unit})"));
            foreach (var point in series.Points)
            {
                // A point without a value is a gap, shown below as a range. It is never drawn as zero.
                if (point.Value is { } value)
                {
                    group.Children.Add(Line($"{point.Day:yyyy-MM-dd}: {value.ToString(CultureInfo.InvariantCulture)}"));
                }
            }

            foreach (var gap in series.Gaps)
            {
                group.Children.Add(Line($"no data {gap.From:yyyy-MM-dd} to {gap.To:yyyy-MM-dd}", "color.text.muted"));
            }

            body.Children.Add(group);
        }

        if (analytics.MoraleSignals.Count > 0)
        {
            var group = Stack("space.xs");
            group.Children.Add(ThemeVisuals.Label("Morale signals"));
            foreach (var signal in analytics.MoraleSignals)
            {
                group.Children.Add(Line($"{signal.Signal}: {signal.Value}"));
            }

            body.Children.Add(group);
        }

        if (analytics.AgentView is { } view)
        {
            // Display only. The framing says what the view is for; agents appear by name, with no rank or score.
            var group = Stack("space.xs");
            group.Children.Add(ThemeVisuals.Label("Per-agent view"));
            group.Children.Add(ThemeVisuals.Muted(view.Framing));
            foreach (var agent in view.Agents)
            {
                group.Children.Add(new TextBlock { Text = agent.DisplayName, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
                foreach (var metric in agent.Metrics)
                {
                    group.Children.Add(Line($"{metric.Metric}: {metric.Value}"));
                }
            }

            body.Children.Add(group);
        }

        return body;
    }

    // Healthy and alert take the health pairs; no data is never shown in a healthy colour.
    private static string StatusPair(string status) => status switch
    {
        "healthy" => "color.health.healthy",
        "alert" => "color.health.failing",
        _ => "color.health.unobserved",
    };

    // An indented line under a label: the large space in from the left.
    private static TextBlock Line(string text, string? colourToken = null)
    {
        var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindLength(line, "space.lg", indent => line.Margin = new Thickness(indent, 0, 0, 0));
        if (colourToken is not null)
        {
            ThemeBinding.BindBrush(line, TextBlock.ForegroundProperty, colourToken);
        }

        return line;
    }

    private static TextBlock Small(string text, string colourToken)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindLength(block, "font.size.small", size => block.FontSize = size);
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, colourToken);
        return block;
    }

    // A raised card with a hairline (doc 101 section 2).
    private static Border Card(Control child, string name)
    {
        var border = new Border { BorderThickness = new Thickness(1), Child = child };
        ThemeBinding.BindBrush(border, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(border, "radius.md");
        ThemeBinding.BindLength(border, "space.md", pad => border.Padding = new Thickness(pad));
        AutomationProperties.SetName(border, name);
        return border;
    }

    // A row of short facts that wraps onto the next line in a narrow pane, so long text is never clipped at the pane edge.
    private static WrapPanel Row(string spacingToken)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        ThemeBinding.BindLength(row, spacingToken, space =>
        {
            row.ItemSpacing = space;
            row.LineSpacing = space;
        });
        return row;
    }

    private static StackPanel Stack(string spacingToken, Orientation orientation = Orientation.Vertical)
    {
        var stack = new StackPanel { Orientation = orientation };
        ThemeBinding.BindLength(stack, spacingToken, space => stack.Spacing = space);
        return stack;
    }
}
