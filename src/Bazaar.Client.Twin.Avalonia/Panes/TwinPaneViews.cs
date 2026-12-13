using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Twin.Panes;

/// <summary>
/// The pane body of the Digital Twin card. The pane module registers it with the pane registry. Colours, sizes, spacing and radii
/// come from theme tokens (one theme file drives every head) and follow a live theme switch.
/// </summary>
internal static class TwinPaneViews
{
    private const string _secondaryTextToken = "color.text.secondary";
    private const string _mutedTextToken = "color.text.muted";
    private const string _dangerTextToken = "color.text.danger";

    internal static StackPanel Card(TwinPaneViewModel twin)
    {
        var body = Spaced(new StackPanel(), "space.md");
        if (twin.Projects.Count == 0)
        {
            body.Children.Add(Colour(new TextBlock { Text = "No twin projects yet." }, _mutedTextToken));
            return body;
        }

        foreach (var project in twin.Projects)
        {
            body.Children.Add(new TextBlock { Text = project.Title, FontWeight = FontWeight.SemiBold });
            body.Children.Add(Section("Facts"));
            if (project.Facts.Count == 0)
            {
                body.Children.Add(Muted("No facts yet."));
            }

            foreach (var fact in project.Facts)
            {
                body.Children.Add(FactRow(fact));
            }

            body.Children.Add(Section("Pages"));
            if (project.Pages.Count == 0)
            {
                body.Children.Add(Muted("No pages yet."));
            }

            foreach (var page in project.Pages)
            {
                body.Children.Add(PageBlock(page));
            }
        }

        return body;
    }

    /// <summary>One fact: a stale label when the server marked it stale, the headline, the meta line and its source refs.</summary>
    private static Border FactRow(TwinFactRow fact)
    {
        var content = Spaced(new StackPanel(), "space.xs");
        if (fact.IsStale)
        {
            content.Children.Add(Colour(new TextBlock { Text = "Stale", FontWeight = FontWeight.SemiBold }, _dangerTextToken));
        }

        content.Children.Add(new TextBlock { Text = fact.Line, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(Muted(fact.Meta));
        if (fact.SourceRefs.Count == 0)
        {
            content.Children.Add(MissingSource());
        }

        foreach (var source in fact.SourceRefs)
        {
            content.Children.Add(Muted(source.Text));
        }

        return Framed(content);
    }

    /// <summary>One prose page: each sentence on its own line, with its source or an explicit missing-source row.</summary>
    private static StackPanel PageBlock(TwinPageRow page)
    {
        var block = Spaced(new StackPanel(), "space.xs");
        block.Children.Add(new TextBlock { Text = page.Page, FontWeight = FontWeight.SemiBold });
        foreach (var sentence in page.Sentences)
        {
            block.Children.Add(Indented(new TextBlock { Text = sentence.Text, TextWrapping = TextWrapping.Wrap }));
            block.Children.Add(Indented(sentence.HasSource ? Muted($"Source {sentence.SourceRef}") : MissingSource()));
        }

        return block;
    }

    private static TextBlock MissingSource() => Small(Colour(new TextBlock { Text = "Missing source" }, _dangerTextToken));

    // A label naming a group of rows: the label size, semibold, secondary text.
    private static TextBlock Section(string text)
    {
        var label = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold };
        ThemeBinding.BindLength(label, "font.size.label", size => label.FontSize = size);
        return Colour(label, _secondaryTextToken);
    }

    private static TextBlock Muted(string text) =>
        Small(Colour(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, _secondaryTextToken));

    private static TextBlock Small(TextBlock block)
    {
        ThemeBinding.BindLength(block, "font.size.small", size => block.FontSize = size);
        return block;
    }

    // A sentence and its source sit one indent step in from the page title.
    private static TextBlock Indented(TextBlock block)
    {
        ThemeBinding.BindLength(block, "space.lg", indent => block.Margin = new Thickness(indent, 0, 0, 0));
        return block;
    }

    // A raised card: the raised surface, a hairline, the card radius and the small padding.
    private static Border Framed(Control child)
    {
        var border = new Border { BorderThickness = new Thickness(1), Child = child };
        ThemeBinding.BindBrush(border, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(border, "radius.md");
        ThemeBinding.BindPadding(border, "space.md", "space.sm");
        return border;
    }

    private static TextBlock Colour(TextBlock block, string token)
    {
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, token);
        return block;
    }

    private static StackPanel Spaced(StackPanel panel, string token)
    {
        ThemeBinding.BindLength(panel, token, space => panel.Spacing = space);
        return panel;
    }
}
