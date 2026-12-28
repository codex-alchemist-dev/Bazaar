using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Org.Panes;

/// <summary>
/// The Org pane body: a lens selector, the reports_to tree and the loan rows. Read-only. Colours, sizes and spacing come from theme
/// tokens and follow a live theme switch; quieter rows (repeats, ended loans, empty states) take the muted text colour instead of a
/// lowered opacity, so their contrast stays checkable.
/// </summary>
internal static class OrgPaneViews
{
    private const string _secondaryTextToken = "color.text.secondary";
    private const string _mutedTextToken = "color.text.muted";

    internal static StackPanel Org(OrgPaneViewModel org)
    {
        var body = Spaced(new StackPanel(), "space.sm");

        var lens = new ComboBox
        {
            ItemsSource = org.Lenses.Select(l => l.Name).ToArray(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(lens, "Org lens");
        var content = Spaced(new StackPanel(), "space.xs");

        var notice = Colour(new TextBlock { Text = OrgPaneViewModel.NoAuthorityNotice, TextWrapping = TextWrapping.Wrap }, _secondaryTextToken);
        ThemeBinding.BindLength(notice, "font.size.caption", size => notice.FontSize = size);

        void Render()
        {
            content.Children.Clear();
            content.Children.Add(Heading("Reports to"));
            if (org.Tree.Count == 0)
            {
                content.Children.Add(Colour(new TextBlock { Text = "No agents in this scope." }, _mutedTextToken));
            }

            foreach (var row in org.Tree)
            {
                var text = new TextBlock
                {
                    Text = row.Label,
                    FontStyle = row.IsRepeat ? FontStyle.Italic : FontStyle.Normal,
                };
                var depth = row.Depth;
                ThemeBinding.BindLength(text, "space.lg", indent => text.Margin = new Thickness(indent * depth, 0, 0, 0));
                if (row.IsRepeat)
                {
                    Colour(text, _mutedTextToken);
                }

                AutomationProperties.SetName(text, row.Label);
                content.Children.Add(text);
            }

            content.Children.Add(Heading("Loans"));
            if (org.Loans.Count == 0)
            {
                content.Children.Add(Colour(new TextBlock { Text = "No loans in this scope." }, _mutedTextToken));
            }

            foreach (var loan in org.Loans)
            {
                var text = new TextBlock { Text = loan.Line, TextWrapping = TextWrapping.Wrap };
                if (loan.IsEnded)
                {
                    Colour(text, _mutedTextToken);
                }

                AutomationProperties.SetName(text, loan.Line);
                content.Children.Add(text);
            }
        }

        lens.SelectionChanged += (_, _) =>
        {
            if (lens.SelectedIndex >= 0 && lens.SelectedIndex < org.Lenses.Count)
            {
                org.SelectLens(org.Lenses[lens.SelectedIndex].ProjectId);
                Render();
            }
        };

        Render();
        body.Children.Add(lens);
        body.Children.Add(notice);
        body.Children.Add(content);
        return body;
    }

    // A section heading: semibold, with the medium spacing above it so the tree and the loans read as two groups.
    private static TextBlock Heading(string text)
    {
        var heading = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold };
        ThemeBinding.BindLength(heading, "space.md", space => heading.Margin = new Thickness(0, space, 0, 0));
        return heading;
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
