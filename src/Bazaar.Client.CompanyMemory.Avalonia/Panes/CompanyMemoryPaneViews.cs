using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.CompanyMemory.Panes;

/// <summary>
/// The pane body of the company memory decision chain. The module registers it with the pane registry. Colours, sizes and spacing
/// come from theme tokens (doc 101 section 1.1): a decision's title leads with its status as a pill, the record path is a machine
/// value in the mono face, and the decided-in note sits beside it in the muted colour instead of in one joined meta string.
/// </summary>
internal static class CompanyMemoryPaneViews
{
    internal static StackPanel DecisionChain(CompanyMemoryPaneViewModel memory)
    {
        var body = Stack("space.md");
        if (memory.Decisions.Count == 0 && memory.Links.Count == 0)
        {
            body.Children.Add(ThemeVisuals.Muted("No decisions recorded."));
            return body;
        }

        var decisions = Stack("space.sm");
        decisions.Children.Add(ThemeVisuals.Label("Decisions"));
        foreach (var decision in memory.Decisions)
        {
            decisions.Children.Add(Decision(decision));
        }

        body.Children.Add(decisions);

        var chain = Stack("space.xs");
        chain.Children.Add(ThemeVisuals.Label("Chain"));
        if (memory.Links.Count == 0)
        {
            chain.Children.Add(Indented(ThemeVisuals.Muted("No supersession links."), "space.lg"));
        }

        foreach (var link in memory.Links)
        {
            chain.Children.Add(Indented(new TextBlock { Text = link.Line, TextWrapping = TextWrapping.Wrap }, "space.lg"));
            foreach (var missing in link.MissingSources)
            {
                var line = new TextBlock { Text = missing, TextWrapping = TextWrapping.Wrap };
                ThemeBinding.BindBrush(line, TextBlock.ForegroundProperty, "color.text.danger");
                chain.Children.Add(Indented(line, "space.xl"));
            }
        }

        body.Children.Add(chain);
        return body;
    }

    private static StackPanel Decision(CompanyMemoryDecisionRow decision)
    {
        var head = Row("space.sm");
        var title = new TextBlock { Text = decision.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        if (decision.IsSuperseded)
        {
            ThemeBinding.BindBrush(title, TextBlock.ForegroundProperty, "color.text.muted");
        }

        head.Children.Add(title);
        head.Children.Add(ThemeVisuals.Pill(SentenceCase(decision.Status), "color.health.unobserved"));

        var meta = Row("space.sm");
        var path = Small(decision.Path, "color.text.secondary");
        path.Bind(TextBlock.FontFamilyProperty, path.GetResourceObservable("Bazaar.font.family.mono"));
        meta.Children.Add(path);
        meta.Children.Add(Small(decision.DecidedText, "color.text.muted"));

        var row = Stack("space.xs");
        row.Children.Add(head);
        if (decision.IsSuperseded)
        {
            row.Children.Add(Small("Replaced by a newer decision.", "color.text.muted"));
        }

        row.Children.Add(meta);
        return Indented(row, "space.lg");
    }

    private static TextBlock Small(string text, string colourToken)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(block, "font.size.small", size => block.FontSize = size);
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, colourToken);
        return block;
    }

    private static T Indented<T>(T control, string indentToken)
        where T : Control
    {
        ThemeBinding.BindLength(control, indentToken, indent => control.Margin = new Thickness(indent, 0, 0, 0));
        return control;
    }

    // Record statuses arrive lower case ("superseded"); a pill reads in sentence case (doc 101 section 1.1).
    private static string SentenceCase(string text) =>
        text.Length == 0 ? text : string.Concat(char.ToUpperInvariant(text[0]).ToString(), text.AsSpan(1));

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
