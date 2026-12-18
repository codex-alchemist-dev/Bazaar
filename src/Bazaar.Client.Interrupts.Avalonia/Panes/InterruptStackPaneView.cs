using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Interrupts.Panes;

/// <summary>
/// The body of the interrupt stack pane. Colours, sizes and spacing come from theme tokens only (doc 101 section 1.1): one raised
/// card per agent, and each frame's state, source and time in their own places and colours instead of one joined meta string.
/// </summary>
internal static class InterruptStackPaneView
{
    internal static Control Create(InterruptStackPaneViewModel pane)
    {
        var body = Stack("space.sm");
        if (pane.Agents.Count == 0)
        {
            body.Children.Add(ThemeVisuals.Muted("No agent is interrupted."));
        }

        foreach (var agent in pane.Agents)
        {
            var card = Stack("space.xs");
            var header = Row("space.sm");
            header.Children.Add(new TextBlock { Text = agent.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(new StackIndicator { Model = agent.Indicator });
            card.Children.Add(header);

            if (agent.OverLimitNote is { } note)
            {
                card.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap });
            }

            foreach (var frame in agent.Frames)
            {
                var line = Row("space.sm");
                var state = Small(frame.IsTop ? "Top" : "Suspended", null);
                state.FontWeight = FontWeight.SemiBold;
                line.Children.Add(state);
                line.Children.Add(Small(frame.Source, "color.text.secondary"));
                line.Children.Add(Small(frame.PushedAt, "color.text.muted"));
                card.Children.Add(line);
                card.Children.Add(Small(frame.Reason, "color.text.secondary"));
            }

            var border = new Border { BorderThickness = new Thickness(1), Child = card };
            ThemeBinding.BindBrush(border, Border.BackgroundProperty, "color.surface.raised");
            ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.default");
            ThemeBinding.BindRadius(border, "radius.md");
            ThemeBinding.BindLength(border, "space.md", pad => border.Padding = new Thickness(pad));
            body.Children.Add(border);
        }

        return new ScrollViewer { Content = body };
    }

    private static TextBlock Small(string text, string? colourToken)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindLength(block, "font.size.small", size => block.FontSize = size);
        if (colourToken is not null)
        {
            ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, colourToken);
        }

        return block;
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
